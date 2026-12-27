using Ink_Canvas.Properties;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.UInk;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        // 橡皮擦系统核心变量
        public bool isUsingGeometryEraser = false;
        private IncrementalStrokeHitTester hitTester = null;

        public double eraserWidth = 64;
        public bool isEraserCircleShape = false;
        public bool isUsingStrokesEraser = false;
        private bool _secAgentStrokeEraseActive;
        private readonly Dictionary<FrameworkElement, string> _secAgentEraseInitialStates = new();

        private Matrix scaleMatrix = new Matrix();

        /// <summary>
        /// 一个正在擦除的指针（笔 / 鼠标 / 每根手指各一份）。
        /// 面积擦每个指针持有独立的增量命中器，线擦共用同一份待删除预览集合。
        /// </summary>
        private sealed class EraserPointerState
        {
            public long Key;
            public bool LineMode;
            public bool UseLiveGpuOverlay;
            public bool IsCircleShape;
            public double WidthDip;
            public double HeightDip;
            public List<EraserSample> Samples;
            public List<Stroke> LiveEraserStrokes;
            public IncrementalStrokeHitTester HitTester;
            public Image Feedback;
            public bool UsesPrimaryFeedback;
            public Point LastPoint;
            public bool HasLastPoint;
        }

        private Dictionary<long, EraserPointerState> _activeErasers = new();
        // 手掌擦 / 传统几何擦除入口的 GPU 实时透明覆盖状态：拖动时用 Destination-Out 预览，抬手一次性截断。
        private bool _geometryEraserUsesLiveGpu;
        private bool _geometryEraserIsCircle;
        private List<EraserSample> _geometryEraserSamples;
        private List<Stroke> _geometryEraserLiveStrokes;
        private bool _committingLiveAreaErase;
        private bool _liveGpuEraserSyncPending;
        private long _lastLiveGpuEraserSyncTicks;
        private static readonly long LiveGpuEraserMinSyncIntervalTicks =
            Math.Max(1, Stopwatch.Frequency / 100); // ~10ms coalescing cap (~100Hz max live redraw)
        // 线擦预览：GPU 干墨启用时留在画布原 Z 序按 0.42 透明度渲染；WPF 回退时使用 StrokeErasePreviewLayer。
        private bool _lineEraseUsesGpuPreview;
        private List<Stroke> _pendingLineEraseStrokes = new();
        private HashSet<Stroke> _pendingLineEraseSet = new();
        private List<DrawingVisual> _pendingLineEraseVisuals = new();
        private VisualCanvas _strokeErasePreviewLayer;

        private const long EraserKeyTouchBase = 1L << 32;
        private const long EraserKeyMouse = 2L << 32;

        // 橡皮擦覆盖层相关控件
        private static readonly Brush EraserOverlayHitTestBrush = CreateFrozenEraserHitTestBrush();
        private System.Windows.Controls.Canvas eraserOverlayCanvas;
        private Image eraserFeedback;
        private TranslateTransform eraserFeedbackTranslateTransform;
        private bool _eraserOverlayEventsHooked;
        private bool _eraserHoverActive;
        private Point _lastEraserHoverOverlayPoint;
        private long _lastEraserTouchTick;

        private static Brush CreateFrozenEraserHitTestBrush()
        {
            var brush = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
            brush.Freeze();
            return brush;
        }

        private void EnsureEraserOverlayReferences()
        {
            eraserOverlayCanvas ??= EraserOverlayCanvas ?? FindName("EraserOverlayCanvas") as System.Windows.Controls.Canvas;
            eraserFeedback ??= EraserFeedback ?? FindName("EraserFeedback") as Image;
            if (eraserFeedback != null)
            {
                eraserFeedback.IsHitTestVisible = false;
                if (eraserFeedbackTranslateTransform == null)
                {
                    eraserFeedbackTranslateTransform = EraserFeedbackTranslateTransform
                        ?? eraserFeedback.RenderTransform as TranslateTransform;
                }
            }
            _strokeErasePreviewLayer ??= StrokeErasePreviewLayer;
        }

        private Point EraserOverlayPointToCanvas(Point overlayPoint)
        {
            if (inkCanvas == null || eraserOverlayCanvas == null)
                return overlayPoint;
            try
            {
                Point screenPoint = eraserOverlayCanvas.PointToScreen(overlayPoint);
                return inkCanvas.PointFromScreen(screenPoint);
            }
            catch
            {
                return overlayPoint;
            }
        }

        private Point CanvasPointToEraserOverlay(Point canvasPoint)
        {
            if (inkCanvas == null || eraserOverlayCanvas == null)
                return canvasPoint;
            try
            {
                Point screenPoint = inkCanvas.PointToScreen(canvasPoint);
                return eraserOverlayCanvas.PointFromScreen(screenPoint);
            }
            catch
            {
                return canvasPoint;
            }
        }

        /// <summary>
        /// 橡皮擦覆盖层加载事件处理
        /// </summary>
        private void EraserOverlayCanvas_Loaded(object sender, RoutedEventArgs e)
        {
            var canvas = (System.Windows.Controls.Canvas)sender;
            eraserOverlayCanvas = canvas;
            EnsureEraserOverlayReferences();

            // 迁移到 ScreenChromeWindow 时 Loaded 会再次触发，避免重复订阅同一组指针事件。
            if (!_eraserOverlayEventsHooked)
            {
                _eraserOverlayEventsHooked = true;
                // d:Visibility is design-time only.  Before this was set explicitly, the
                // overlay was Visible from the first frame even though the eraser was not
                // active; that full-window visual layer made startup hit testing dependent on
                // the first tool/settings action.  Keep it completely inert until enabled.
                canvas.IsHitTestVisible = false;
                canvas.Visibility = Visibility.Collapsed;
                canvas.Background = Brushes.Transparent;

                // 绑定事件处理：笔/鼠标/触摸统一走按指针隔离的擦除状态，
                // 多指书写模式下每根手指可以同时各擦各的；笔悬停与鼠标移动不按下时同步显示面积擦外框。
                canvas.StylusDown += EraserOverlay_StylusDown;
                canvas.StylusMove += EraserOverlay_StylusMove;
                canvas.StylusEnter += EraserOverlay_StylusInAirMove;
                canvas.StylusInAirMove += EraserOverlay_StylusInAirMove;
                canvas.StylusUp += EraserOverlay_StylusUp;
                canvas.StylusLeave += EraserOverlay_StylusLeave;
                canvas.StylusOutOfRange += EraserOverlay_StylusLeave;
                canvas.TouchDown += EraserOverlay_TouchDown;
                canvas.TouchMove += EraserOverlay_TouchMove;
                canvas.TouchUp += EraserOverlay_TouchUp;
                canvas.MouseEnter += EraserOverlay_MouseMove;
                canvas.MouseDown += EraserOverlay_MouseDown;
                canvas.MouseMove += EraserOverlay_MouseMove;
                canvas.MouseUp += EraserOverlay_MouseUp;
                canvas.MouseLeave += EraserOverlay_MouseLeave;
                canvas.LostTouchCapture += EraserOverlay_LostTouchCapture;
                canvas.LostStylusCapture += EraserOverlay_LostStylusCapture;
                canvas.LostMouseCapture += EraserOverlay_LostMouseCapture;
            }

            // 设置橡皮擦样式
            UpdateEraserStyle();

            // 启动/恢复会话可能已经先进入擦除模式；Loaded 时再按当前真实模式
            // 校准一次，避免覆盖层保持 Collapsed 后输入落到 WPF 原生直接删除。
            SyncEraserOverlayForCurrentEditingMode();
        }

        /// <summary>
        /// 更新橡皮擦样式
        /// </summary>
        private void UpdateEraserStyle()
        {
            EnsureEraserOverlayReferences();
            if (eraserFeedback == null) return;

            // 根据橡皮擦形状选择对应的图像资源
            string resourceKey = isEraserCircleShape ? "EllipseEraserImageSource" : "RectangleEraserImageSource";
            var imageSource = TryFindResource(resourceKey) as DrawingImage;

            if (imageSource != null)
            {
                eraserFeedback.Source = imageSource;
            }

            if (_eraserHoverActive && CanShowAreaEraserHoverFeedback())
            {
                UpdateAreaEraserHoverFeedback(_lastEraserHoverOverlayPoint);
            }
        }

        private bool CanShowAreaEraserHoverFeedback()
        {
            if (inkCanvas == null || eraserOverlayCanvas == null || eraserFeedback == null)
                return false;
            if (isPalmEraserActive || isUsingGeometryEraser)
                return false;
            if (_activeErasers != null && _activeErasers.Count > 0)
                return false;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint)
                return false;
            return eraserOverlayCanvas.Visibility == Visibility.Visible
                && eraserOverlayCanvas.IsHitTestVisible;
        }

        internal void UpdateAreaEraserHoverFeedback(Point overlayPoint)
        {
            EnsureEraserOverlayReferences();
            if (!CanShowAreaEraserHoverFeedback())
            {
                HideAreaEraserHoverFeedback();
                return;
            }
            if (!double.IsFinite(overlayPoint.X) || !double.IsFinite(overlayPoint.Y))
                return;

            if (eraserFeedback.Source == null)
                UpdateEraserStyle();

            double width = Math.Max(eraserWidth, 10);
            double height = isEraserCircleShape ? width : width * 56 / 38;

            eraserFeedback.IsHitTestVisible = false;
            eraserFeedback.Width = width;
            eraserFeedback.Height = height;
            if (eraserFeedbackTranslateTransform != null)
            {
                eraserFeedbackTranslateTransform.X = overlayPoint.X - width / 2;
                eraserFeedbackTranslateTransform.Y = overlayPoint.Y - height / 2;
            }
            if (eraserFeedback.Visibility != Visibility.Visible)
                eraserFeedback.Visibility = Visibility.Visible;

            _lastEraserHoverOverlayPoint = overlayPoint;
            _eraserHoverActive = true;
        }

        internal void HideAreaEraserHoverFeedback()
        {
            _eraserHoverActive = false;
            if ((_activeErasers == null || _activeErasers.Count == 0) && !isUsingGeometryEraser)
            {
                if (eraserFeedback != null && eraserFeedback.Visibility != Visibility.Collapsed)
                    eraserFeedback.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 橡皮擦按下事件处理
        /// </summary>
        private StylusShape CreateGeometryEraserShape()
        {
            double height = isPalmEraserActive ? _palmHeight
                : isEraserCircleShape ? eraserWidth : eraserWidth * 56 / 38;
            return isEraserCircleShape
                ? new EllipseStylusShape(eraserWidth, height)
                : new RectangleStylusShape(eraserWidth, height);
        }

        private bool HasFrozenStrokesOnCanvas()
        {
            if (inkCanvas?.Strokes == null || inkCanvas.Strokes.Count == 0)
                return false;
            foreach (Stroke stroke in inkCanvas.Strokes)
            {
                if (stroke != null && stroke.ContainsPropertyData(FrozenStrokePropertyGuid))
                    return true;
            }
            return false;
        }

        private bool CanUseLiveGpuAreaEraser()
            => _gpuInkHost?.IsActive == true
               && inkCanvas != null
               && !HasFrozenStrokesOnCanvas();

        internal bool HasActiveLiveGpuAreaErasers()
        {
            if (_geometryEraserUsesLiveGpu && _geometryEraserLiveStrokes != null && _geometryEraserLiveStrokes.Count > 0)
                return true;
            if (_activeErasers != null)
            {
                foreach (var state in _activeErasers.Values)
                {
                    if (state.UseLiveGpuOverlay && state.LiveEraserStrokes != null && state.LiveEraserStrokes.Count > 0)
                        return true;
                }
            }
            return false;
        }

        private static bool AppendLiveAreaEraserSample(
            List<EraserSample> samples,
            ref List<Stroke> liveStrokes,
            bool isCircle,
            Point pt,
            double width,
            double height)
        {
            if (!double.IsFinite(pt.X) || !double.IsFinite(pt.Y)
                || !double.IsFinite(width) || !double.IsFinite(height)
                || width <= 0 || height <= 0)
                return false;

            if (samples.Count > 0)
            {
                var prev = samples[^1];
                double dx = pt.X - prev.Point.X;
                double dy = pt.Y - prev.Point.Y;
                if (dx * dx + dy * dy < 2.25
                    && Math.Abs(width - prev.Width) <= 0.5
                    && Math.Abs(height - prev.Height) <= 0.5)
                {
                    return false;
                }
            }

            samples.Add(new EraserSample(pt, width, height));

            if (liveStrokes != null && liveStrokes.Count > 0)
            {
                Stroke tail = liveStrokes[^1];
                var da = tail.DrawingAttributes;
                double targetW = isCircle ? Math.Sqrt(width * height) : width;
                double targetH = isCircle ? targetW : height;
                if (Math.Abs(da.Width - targetW) <= 0.5 && Math.Abs(da.Height - targetH) <= 0.5
                    && pt.X >= StylusPoint.MinXY && pt.X <= StylusPoint.MaxXY
                    && pt.Y >= StylusPoint.MinXY && pt.Y <= StylusPoint.MaxXY)
                {
                    tail.StylusPoints.Add(new StylusPoint(pt.X, pt.Y, 0.5f));
                    return true;
                }
            }

            liveStrokes = StrokeEraseHelper.BuildLiveEraserStrokes(samples, isCircle);
            return liveStrokes.Count > 0;
        }

        private void RequestLiveGpuAreaEraserOverlaySync(bool immediate)
        {
            if (immediate)
            {
                _liveGpuEraserSyncPending = false;
                SyncLiveGpuAreaEraserOverlay();
                return;
            }

            long now = Stopwatch.GetTimestamp();
            if (!_liveGpuEraserSyncPending
                && (_lastLiveGpuEraserSyncTicks == 0
                    || now - _lastLiveGpuEraserSyncTicks >= LiveGpuEraserMinSyncIntervalTicks))
            {
                SyncLiveGpuAreaEraserOverlay();
                return;
            }

            if (_liveGpuEraserSyncPending)
                return;

            _liveGpuEraserSyncPending = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_liveGpuEraserSyncPending)
                    return;
                _liveGpuEraserSyncPending = false;
                if (HasActiveLiveGpuAreaErasers())
                    SyncLiveGpuAreaEraserOverlay();
            }), System.Windows.Threading.DispatcherPriority.Render);
        }

        private void SyncLiveGpuAreaEraserOverlay()
        {
            _liveGpuEraserSyncPending = false;
            var host = _gpuInkHost;
            if (host == null || !host.IsActive)
                return;

            var combined = new List<Stroke>();
            if (_geometryEraserUsesLiveGpu && _geometryEraserLiveStrokes != null)
                combined.AddRange(_geometryEraserLiveStrokes);
            if (_activeErasers != null)
            {
                foreach (var state in _activeErasers.Values)
                {
                    if (state.UseLiveGpuOverlay && state.LiveEraserStrokes != null)
                        combined.AddRange(state.LiveEraserStrokes);
                }
            }

            _lastLiveGpuEraserSyncTicks = Stopwatch.GetTimestamp();
            if (combined.Count > 0)
                host.UpdateLiveEraserStrokes(combined);
            else
                host.ClearLiveEraserStrokes(presentRestore: true);
        }

        private void CommitLiveGpuAreaEraseBatch(IReadOnlyList<(List<EraserSample> Samples, bool IsCircle)> trajectories)
        {
            _liveGpuEraserSyncPending = false;
            if (inkCanvas?.Strokes == null || trajectories == null || trajectories.Count == 0)
                return;

            var host = _gpuInkHost;
            bool hadOverlay = host?.HasActiveLiveOverlay == true;
            bool anyChanged = false;
            var previousCommitType = _currentCommitType;

            _committingLiveAreaErase = true;
            _currentCommitType = CommitReason.CodeInput;
            host?.BeginBatchUpdate();
            try
            {
                for (int i = 0; i < trajectories.Count; i++)
                {
                    var (samples, isCircle) = trajectories[i];
                    if (samples == null || samples.Count == 0) continue;
                    var result = StrokeEraseHelper.ApplyAreaErase(
                        inkCanvas.Strokes,
                        samples,
                        isCircle,
                        FrozenStrokePropertyGuid);
                    if (!result.HasChanges) continue;
                    anyChanged = true;
                    ReplacedStroke ??= new StrokeCollection();
                    AddedStroke ??= new StrokeCollection();
                    foreach (Stroke replaced in result.Replaced)
                    {
                        if (AddedStroke.Contains(replaced))
                            AddedStroke.Remove(replaced);
                        else if (!ReplacedStroke.Contains(replaced))
                            ReplacedStroke.Add(replaced);
                    }
                    foreach (Stroke added in result.Added)
                    {
                        if (!AddedStroke.Contains(added))
                            AddedStroke.Add(added);
                    }
                }
            }
            finally
            {
                _currentCommitType = previousCommitType;
                _committingLiveAreaErase = false;
                if (hadOverlay)
                    host?.ClearLiveEraserStrokes(presentRestore: false);
                host?.EndBatchUpdate(flushImmediately: true);
            }

            if (HasActiveLiveGpuAreaErasers())
            {
                SyncLiveGpuAreaEraserOverlay();
            }
            else if (host?.HasActiveLiveOverlay == true)
            {
                // 轨迹未命中任何笔迹时，Flush 不会重绘 L2；主动把底层无损画面恢复到呈现目标。
                host.ClearLiveEraserStrokes(presentRestore: true);
            }
            else if (!anyChanged && hadOverlay)
            {
                host?.ClearLiveEraserStrokes(presentRestore: true);
            }
        }

        private void EraserOverlay_PointerDown(object sender)
        {
            _secAgentEraseInitialStates.Clear();
            if (currentSelectedElement != null)
            {
                currentSelectedElement.ReleaseMouseCapture();
                UnselectElement(currentSelectedElement);
                currentSelectedElement = null;
            }
            if (TryBlockFrozenPageMutation("擦除冻结页面")) return;
            if (isUsingGeometryEraser) return;

            // 锁定
            isUsingGeometryEraser = true;

            // 计算高度
            var _h = isPalmEraserActive ? _palmHeight
                : isEraserCircleShape ? eraserWidth : eraserWidth * 56 / 38;

            _geometryEraserUsesLiveGpu = !isUsingStrokesEraser && CanUseLiveGpuAreaEraser();
            _geometryEraserIsCircle = isEraserCircleShape;
            _geometryEraserSamples = _geometryEraserUsesLiveGpu ? new List<EraserSample>(64) : null;
            _geometryEraserLiveStrokes = null;

            if (!_geometryEraserUsesLiveGpu)
            {
                // 初始化碰撞检测器（WPF 回退或页面含冻结笔迹时使用）
                hitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
                hitTester.StrokeHit += EraserGeometry_StrokeHit;
            }

            // 计算缩放矩阵
            var scaleX = eraserWidth / 38;
            var scaleY = _h / 56;
            scaleMatrix = new Matrix();
            scaleMatrix.ScaleAt(scaleX, scaleY, 0, 0);

            // 设置橡皮擦反馈大小
            if (eraserFeedback != null)
            {
                eraserFeedback.Width = isPalmEraserActive ? eraserWidth : Math.Max(eraserWidth, 10);
                eraserFeedback.Height = _h;
                eraserFeedback.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                eraserFeedback.Visibility = Visibility.Collapsed;
            }
        }

        private void CommitPendingGeometryEraseHistory()
        {
            if (ReplacedStroke == null && AddedStroke == null) return;

            timeMachine.CommitStrokeEraseHistory(ReplacedStroke, AddedStroke);
            MarkCurrentPageInkChanged();
            AddedStroke = null;
            ReplacedStroke = null;
        }

        /// <summary>
        /// 橡皮擦移动事件处理
        /// </summary>
        private void EraserOverlay_PointerMove(object sender, Point pt)
        {
            if (TryBlockFrozenPageMutation("擦除冻结页面")) return;
            if (!isUsingGeometryEraser) return;

            EraseSecAgentSceneElementsAt(pt);

            if (isUsingStrokesEraser)
            {
                // 笔画橡皮擦模式
                var _filtered = inkCanvas.Strokes.HitTest(pt).Where(stroke => !stroke.ContainsPropertyData(FrozenStrokePropertyGuid));
                var filtered = _filtered as Stroke[] ?? _filtered.ToArray();
                if (!filtered.Any()) return;
                inkCanvas.Strokes.Remove(new StrokeCollection(filtered));
            }
            else
            {
                // 几何橡皮擦模式
                // 显示橡皮擦反馈
                if (eraserFeedback != null && eraserFeedback.Visibility == Visibility.Collapsed)
                {
                    eraserFeedback.Visibility = Visibility.Visible;
                }

                // 更新橡皮擦位置：控件折叠或刚改尺寸时 ActualWidth/ActualHeight 可能仍是 0/旧值，
                // 直接用它居中会让图标从触点向下偏移。优先用显式设置的 Width/Height。
                if (eraserFeedbackTranslateTransform != null)
                {
                    Point overlayPt = CanvasPointToEraserOverlay(pt);
                    double feedbackWidth = eraserFeedback.Width;
                    double feedbackHeight = eraserFeedback.Height;
                    if (!(feedbackWidth > 0)) feedbackWidth = eraserFeedback.ActualWidth;
                    if (!(feedbackHeight > 0)) feedbackHeight = eraserFeedback.ActualHeight;
                    if (feedbackWidth > 0) eraserFeedbackTranslateTransform.X = overlayPt.X - feedbackWidth / 2;
                    if (feedbackHeight > 0) eraserFeedbackTranslateTransform.Y = overlayPt.Y - feedbackHeight / 2;
                }

                // 添加点到实时 GPU 透明覆盖或 WPF 碰撞检测器
                if (_geometryEraserUsesLiveGpu && _geometryEraserSamples != null)
                {
                    double w = Math.Max(eraserWidth, 1.0);
                    double h = isPalmEraserActive ? Math.Max(_palmHeight, 1.0)
                        : isEraserCircleShape ? w : w * 56 / 38;
                    if (AppendLiveAreaEraserSample(
                            _geometryEraserSamples,
                            ref _geometryEraserLiveStrokes,
                            _geometryEraserIsCircle,
                            pt, w, h))
                    {
                        RequestLiveGpuAreaEraserOverlaySync(immediate: _geometryEraserSamples.Count <= 2);
                    }
                }
                else if (hitTester != null)
                {
                    hitTester.AddPoint(pt);
                }
            }
        }

        // ================= 多指针擦除（笔 / 鼠标 / 触摸） =================

        private bool CanUseOverlayEraserPointer()
        {
            if (inkCanvas == null || eraserOverlayCanvas == null) return false;
            if (isPalmEraserActive) return false;
            // 展台线擦保留原生触摸路径（覆盖层在展台下不启用），避免阻断展台双指手势。
            if (_isVideoPresenterSpecialMode && inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                return false;
            return inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke;
        }

        /// <summary>
        /// 兜底：橡皮模式下若触摸已落到 InkCanvas（覆盖层意外失活），仍由覆盖层接管，
        /// 避免 WPF 原生 EraseByStroke 抢先直接删除而绕过半透明预览。
        /// </summary>
        private bool TryTakeOverEraserTouchFromInkCanvas(TouchEventArgs e)
        {
            if (_isVideoPresenterSpecialMode || IsExternalAnnotationActive || IsCurrentPageFrozen)
                return false;
            if (isPalmEraserActive || inkCanvas == null || eraserOverlayCanvas == null) return false;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
                return false;

            SyncEraserOverlayForCurrentEditingMode();
            if (!eraserOverlayCanvas.IsHitTestVisible) return false;
            if (!eraserOverlayCanvas.CaptureTouch(e.TouchDevice)) return false;

            StartEraserPointer(EraserKeyTouchBase + e.TouchDevice.Id,
                e.GetTouchPoint(inkCanvas).Position, false);
            e.Handled = true;
            return true;
        }

        private void EraserOverlay_StylusInAirMove(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice == null || e.StylusDevice.TabletDevice?.Type == TabletDeviceType.Touch) return;
            Point overlayPoint = e.GetPosition(eraserOverlayCanvas);
            NoteStylusHoverActivity(EraserOverlayPointToCanvas(overlayPoint));
            if (_activeErasers.ContainsKey(e.StylusDevice.Id))
            {
                ReleaseOverlayPointerCapture(eraserOverlayCanvas, e.StylusDevice, null);
                EndEraserPointer(e.StylusDevice.Id);
            }
            UpdateAreaEraserHoverFeedback(overlayPoint);
        }

        private void EraserOverlay_StylusLeave(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            HideAreaEraserHoverFeedback();
        }

        private void EraserOverlay_StylusDown(object sender, StylusDownEventArgs e)
        {
            // 触摸提升出来的 Stylus 事件由 Touch 事件处理，避免同一根手指启动两次擦除。
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            if (!CanUseOverlayEraserPointer())
            {
                SyncEraserOverlayForCurrentEditingMode();
                return;
            }

            Point overlayPoint = e.GetPosition(eraserOverlayCanvas);
            Point canvasPoint = EraserOverlayPointToCanvas(overlayPoint);
            NoteStylusHoverActivity(canvasPoint);

            // 笔尾始终按面积擦处理（与 MainWindow_StylusDown 的既有行为保持一致）。
            if (e.StylusDevice.Inverted && inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                inkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;

            _eraserHoverActive = false;
            StartEraserPointer(e.StylusDevice.Id, canvasPoint, e.StylusDevice.Inverted);
            if (_activeErasers.ContainsKey(e.StylusDevice.Id))
            {
                eraserOverlayCanvas.CaptureStylus();
                e.Handled = true;
            }
        }

        private void EraserOverlay_StylusMove(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            Point overlayPoint = e.GetPosition(eraserOverlayCanvas);
            Point canvasPoint = EraserOverlayPointToCanvas(overlayPoint);
            NoteStylusHoverActivity(canvasPoint);
            if (_activeErasers.ContainsKey(e.StylusDevice.Id))
            {
                MoveEraserPointer(e.StylusDevice.Id, canvasPoint);
            }
            else if (e.StylusDevice.InAir)
            {
                UpdateAreaEraserHoverFeedback(overlayPoint);
            }
        }

        private void EraserOverlay_StylusUp(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            Point overlayPoint = e.GetPosition(eraserOverlayCanvas);
            NoteStylusHoverActivity(EraserOverlayPointToCanvas(overlayPoint));
            bool hadActive = _activeErasers.ContainsKey(e.StylusDevice.Id);
            if (hadActive || eraserOverlayCanvas.IsStylusCaptured)
                ReleaseOverlayPointerCapture(eraserOverlayCanvas, e.StylusDevice, null);
            if (hadActive)
            {
                EndEraserPointer(e.StylusDevice.Id);
            }
            if (eraserOverlayCanvas.IsStylusOver)
                UpdateAreaEraserHoverFeedback(overlayPoint);
        }

        /// <summary>触摸会同时提升出 Mouse 事件；有任何触摸擦除时忽略鼠标副本，避免一根手指擦两次。</summary>
        private bool HasActiveTouchEraser()
            => _activeErasers != null
               && _activeErasers.Keys.Any(key => key >= EraserKeyTouchBase && key < EraserKeyMouse);

        private void EraserOverlay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // 由笔/触摸提升出的鼠标事件交给 Stylus/Touch 路径，避免重复擦除。
            if (e.ChangedButton != MouseButton.Left || e.StylusDevice != null) return;
            if (HasActiveTouchEraser()) return;
            if (!CanUseOverlayEraserPointer())
            {
                SyncEraserOverlayForCurrentEditingMode();
                return;
            }
            _eraserHoverActive = false;
            StartEraserPointer(EraserKeyMouse, EraserOverlayPointToCanvas(e.GetPosition(eraserOverlayCanvas)), false);
            if (_activeErasers.ContainsKey(EraserKeyMouse))
            {
                eraserOverlayCanvas.CaptureMouse();
                e.Handled = true;
            }
        }

        private void EraserOverlay_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.StylusDevice != null || IsPromotedTouchOrPenMessage()) return;
            if (HasActiveTouchEraser()) return;
            Point overlayPoint = e.GetPosition(eraserOverlayCanvas);
            if (e.LeftButton == MouseButtonState.Pressed)
            {
                MoveEraserPointer(EraserKeyMouse, EraserOverlayPointToCanvas(overlayPoint));
                return;
            }
            if (_activeErasers.ContainsKey(EraserKeyMouse))
            {
                ReleaseOverlayPointerCapture(eraserOverlayCanvas, null, null);
                EndEraserPointer(EraserKeyMouse);
            }
            if (_lastEraserTouchTick != 0 && Environment.TickCount64 - _lastEraserTouchTick < 350)
                return;
            UpdateAreaEraserHoverFeedback(overlayPoint);
        }

        private void EraserOverlay_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || e.StylusDevice != null) return;
            bool hadActive = _activeErasers.ContainsKey(EraserKeyMouse);
            if (hadActive || eraserOverlayCanvas.IsMouseCaptured)
                ReleaseOverlayPointerCapture(eraserOverlayCanvas, null, null);
            if (hadActive)
            {
                EndEraserPointer(EraserKeyMouse);
                e.Handled = true;
            }
            if (eraserOverlayCanvas.IsMouseOver)
                UpdateAreaEraserHoverFeedback(e.GetPosition(eraserOverlayCanvas));
        }

        private void EraserOverlay_MouseLeave(object sender, MouseEventArgs e)
        {
            HideAreaEraserHoverFeedback();
        }

        private void EraserOverlay_TouchDown(object sender, TouchEventArgs e)
        {
            _lastEraserTouchTick = Environment.TickCount64;
            if (!CanUseOverlayEraserPointer())
            {
                SyncEraserOverlayForCurrentEditingMode();
                return;
            }

            // 双指手势优先：先进入画布手势跟踪，第二指按下时直接切手势并终止擦除。
            if (TrackCanvasGestureTouchDown(e))
            {
                CancelActiveEraserPointersForGesture();
                return;
            }
            if (TryStartCanvasGesture(e))
            {
                CancelActiveEraserPointersForGesture();
                return;
            }

            // 触摸会先提升出一次鼠标按下，若鼠标副本已经开擦，这里收回它。
            if (_activeErasers.ContainsKey(EraserKeyMouse))
            {
                EndEraserPointer(EraserKeyMouse);
                eraserOverlayCanvas.ReleaseMouseCapture();
            }

            HideAreaEraserHoverFeedback();
            var key = EraserKeyTouchBase + e.TouchDevice.Id;
            StartEraserPointer(key, EraserOverlayPointToCanvas(e.GetTouchPoint(eraserOverlayCanvas).Position), false);
            if (_activeErasers.ContainsKey(key))
            {
                eraserOverlayCanvas.CaptureTouch(e.TouchDevice);
            }
        }

        private void EraserOverlay_TouchMove(object sender, TouchEventArgs e)
        {
            _lastEraserTouchTick = Environment.TickCount64;
            if (TryHandleCanvasGestureTouchMove(e)) return;
            MoveEraserPointer(EraserKeyTouchBase + e.TouchDevice.Id,
                EraserOverlayPointToCanvas(e.GetTouchPoint(eraserOverlayCanvas).Position));
        }

        private void EraserOverlay_TouchUp(object sender, TouchEventArgs e)
        {
            _lastEraserTouchTick = Environment.TickCount64;
            if (TryHandleCanvasGestureTouchUp(e)) return;
            var key = EraserKeyTouchBase + e.TouchDevice.Id;
            ReleaseOverlayPointerCapture(eraserOverlayCanvas, null, e.TouchDevice);
            if (!_activeErasers.ContainsKey(key)) return;
            EndEraserPointer(key);
        }

        private void EraserOverlay_LostTouchCapture(object sender, TouchEventArgs e)
        {
            ReleaseCanvasGestureContactFromOverlay(e.TouchDevice.Id);
            var key = EraserKeyTouchBase + e.TouchDevice.Id;
            if (_activeErasers.ContainsKey(key)) EndEraserPointer(key);
        }

        private void EraserOverlay_LostStylusCapture(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            if (_activeErasers.ContainsKey(e.StylusDevice.Id)) EndEraserPointer(e.StylusDevice.Id);
        }

        private void EraserOverlay_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_activeErasers.ContainsKey(EraserKeyMouse)) EndEraserPointer(EraserKeyMouse);
        }

        private void ReleaseOverlayPointerCapture(UIElement element, StylusDevice stylusDevice, TouchDevice touchDevice)
        {
            if (element == null) return;
            try
            {
                if (touchDevice != null) element.ReleaseTouchCapture(touchDevice);
                else if (stylusDevice != null) element.ReleaseStylusCapture();
                else element.ReleaseMouseCapture();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void StartEraserPointer(long key, Point point, bool forceAreaMode)
        {
            if (key < 0) return;
            if (TryBlockFrozenPageMutation("擦除冻结页面")) return;
            if (_activeErasers.ContainsKey(key))
            {
                MoveEraserPointer(key, point);
                return;
            }

            if (currentSelectedElement != null)
            {
                currentSelectedElement.ReleaseMouseCapture();
                UnselectElement(currentSelectedElement);
                currentSelectedElement = null;
            }
            if (_activeErasers.Count == 0)
                _secAgentEraseInitialStates?.Clear();

            var state = new EraserPointerState
            {
                Key = key,
                // 以画布当前真实模式为准：笔尾/手掌擦会临时改写或恢复模式，
                // 单独的 isUsingStrokesEraser 缓存可能滞后并让后续线擦走错分支。
                LineMode = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke && !forceAreaMode,
                LastPoint = point,
                HasLastPoint = true
            };
            _activeErasers[key] = state;

            if (state.LineMode)
            {
                EraseStrokesAlongSegment(point, point);
                return;
            }

            if (CanUseLiveGpuAreaEraser())
            {
                double width = Math.Max(eraserWidth, 1.0);
                double height = isEraserCircleShape ? width : width * 56 / 38;
                state.UseLiveGpuOverlay = true;
                state.IsCircleShape = isEraserCircleShape;
                state.WidthDip = width;
                state.HeightDip = height;
                state.Samples = new List<EraserSample>(64);
                AppendLiveAreaEraserSample(
                    state.Samples,
                    ref state.LiveEraserStrokes,
                    state.IsCircleShape,
                    point,
                    width,
                    height);
                RequestLiveGpuAreaEraserOverlaySync(immediate: true);
            }
            else
            {
                try
                {
                    state.HitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
                    state.HitTester.StrokeHit += EraserGeometry_StrokeHit;
                    state.HitTester.AddPoint(point);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
            ShowEraserPointerFeedback(state, point);
        }

        private void MoveEraserPointer(long key, Point point)
        {
            if (!_activeErasers.TryGetValue(key, out var state)) return;
            if (TryBlockFrozenPageMutation("擦除冻结页面"))
            {
                EndEraserPointer(key);
                return;
            }

            EraseSecAgentSceneElementsAt(point);
            if (state.LineMode)
            {
                EraseStrokesAlongSegment(state.HasLastPoint ? state.LastPoint : point, point);
            }
            else if (state.UseLiveGpuOverlay && state.Samples != null)
            {
                if (AppendLiveAreaEraserSample(
                        state.Samples,
                        ref state.LiveEraserStrokes,
                        state.IsCircleShape,
                        point,
                        state.WidthDip,
                        state.HeightDip))
                {
                    RequestLiveGpuAreaEraserOverlaySync(immediate: false);
                }
                ShowEraserPointerFeedback(state, point);
            }
            else
            {
                try { state.HitTester?.AddPoint(point); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                ShowEraserPointerFeedback(state, point);
            }

            state.LastPoint = point;
            state.HasLastPoint = true;
        }

        private void EndEraserPointer(long key)
        {
            if (!_activeErasers.TryGetValue(key, out var state)) return;
            _activeErasers.Remove(key);

            if (state.UseLiveGpuOverlay)
            {
                var samples = state.Samples;
                bool isCircle = state.IsCircleShape;
                state.UseLiveGpuOverlay = false;
                state.Samples = null;
                state.LiveEraserStrokes = null;
                if (samples != null && samples.Count > 0)
                {
                    CommitLiveGpuAreaEraseBatch(new[] { (samples, isCircle) });
                }
                else
                {
                    SyncLiveGpuAreaEraserOverlay();
                }
            }

            if (state.HitTester != null)
            {
                state.HitTester.StrokeHit -= EraserGeometry_StrokeHit;
                try { state.HitTester.EndHitTesting(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                state.HitTester = null;
            }
            RemoveEraserPointerFeedback(state);

            if (_activeErasers.Count == 0) FinishEraserPointerGesture();
        }

        private void FinishEraserPointerGesture()
        {
            EndSecAgentStrokeErase();
            CommitPendingSecAgentEraseHistory();
            CommitPendingGeometryEraseHistory();
            FinalizePendingLineErase();
            if (eraserOverlayCanvas != null)
                InputCaptureHelper.ReleaseOwnedCaptures(eraserOverlayCanvas);
            if (BlackboardUIGridForInkReplay != null)
                BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            if (ViewboxFloatingBar != null)
                ViewboxFloatingBar.IsHitTestVisible = true;
            HandleEraserOperationEnded();
        }

        /// <summary>
        /// 双指手势接管画布时调用：结束所有指针擦除（线擦预览立即生效），
        /// 之后两指用于移动/缩放/旋转画布。
        /// </summary>
        internal void CancelActiveEraserPointersForGesture()
        {
            // 先清理擦除状态，再释放覆盖层捕获，保证 LostTouchCapture 不会重复收尾、
            // 也不会在手势开始时误启动橡皮擦自动切回计时器。
            EndAllEraserPointers();
            try { eraserOverlayCanvas?.ReleaseAllTouchCaptures(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>结束全部指针擦除；已划过的线擦预览在这里真正删除并合并撤销记录。</summary>
        private void EndAllEraserPointers()
        {
            if (_activeErasers == null) return;
            if (_activeErasers.Count == 0 && (_pendingLineEraseStrokes?.Count ?? 0) == 0) return;

            List<(List<EraserSample> Samples, bool IsCircle)> liveTrajectories = null;
            foreach (var state in _activeErasers.Values.ToArray())
            {
                if (state.UseLiveGpuOverlay)
                {
                    if (state.Samples != null && state.Samples.Count > 0)
                    {
                        liveTrajectories ??= new List<(List<EraserSample>, bool)>();
                        liveTrajectories.Add((state.Samples, state.IsCircleShape));
                    }
                    state.UseLiveGpuOverlay = false;
                    state.Samples = null;
                    state.LiveEraserStrokes = null;
                }
                if (state.HitTester != null)
                {
                    state.HitTester.StrokeHit -= EraserGeometry_StrokeHit;
                    try { state.HitTester.EndHitTesting(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    state.HitTester = null;
                }
                RemoveEraserPointerFeedback(state);
            }
            _activeErasers.Clear();
            if (liveTrajectories != null)
                CommitLiveGpuAreaEraseBatch(liveTrajectories);
            EndSecAgentStrokeErase();
            CommitPendingSecAgentEraseHistory();
            CommitPendingGeometryEraseHistory();
            FinalizePendingLineErase();
        }

        private void ShowEraserPointerFeedback(EraserPointerState state, Point point)
        {
            EnsureEraserOverlayReferences();
            if (eraserOverlayCanvas == null) return;
            if (eraserFeedback != null && eraserFeedback.Source == null)
                UpdateEraserStyle();

            Point overlayPoint = CanvasPointToEraserOverlay(point);
            double width = Math.Max(eraserWidth, 10);
            double height = isEraserCircleShape ? width : width * 56 / 38;

            var feedback = state.Feedback;
            if (feedback == null)
            {
                // 第一个指针复用原有的橡皮擦反馈图；其余手指各创建一份，
                // 保证多指同时擦除时每根手指都有位置提示。
                if (eraserFeedback != null && !_activeErasers.Values.Any(s => s.UsesPrimaryFeedback))
                {
                    feedback = eraserFeedback;
                    state.UsesPrimaryFeedback = true;
                }
                else if (eraserFeedback != null)
                {
                    feedback = new Image
                    {
                        Source = eraserFeedback.Source,
                        Width = width,
                        Height = height,
                        IsHitTestVisible = false
                    };
                    eraserOverlayCanvas.Children.Add(feedback);
                }
                else return;
                state.Feedback = feedback;
            }

            if (state.UsesPrimaryFeedback)
            {
                feedback.Width = width;
                feedback.Height = height;
                feedback.Visibility = Visibility.Visible;
                if (eraserFeedbackTranslateTransform != null)
                {
                    eraserFeedbackTranslateTransform.X = overlayPoint.X - width / 2;
                    eraserFeedbackTranslateTransform.Y = overlayPoint.Y - height / 2;
                }
            }
            else
            {
                feedback.Width = width;
                feedback.Height = height;
                System.Windows.Controls.Canvas.SetLeft(feedback, overlayPoint.X - width / 2);
                System.Windows.Controls.Canvas.SetTop(feedback, overlayPoint.Y - height / 2);
            }
        }

        private void RemoveEraserPointerFeedback(EraserPointerState state)
        {
            if (state.Feedback == null) return;
            if (state.UsesPrimaryFeedback)
            {
                state.Feedback.Visibility = Visibility.Collapsed;
            }
            else
            {
                eraserOverlayCanvas?.Children.Remove(state.Feedback);
            }
            state.Feedback = null;
            state.UsesPrimaryFeedback = false;
        }

        /// <summary>
        /// 线擦：沿移动轨迹采样命中整条笔迹，摘下画布放进半透明预览层，
        /// 等所有手指抬起后再统一删除并提交一条撤销记录。
        /// </summary>
        private void EraseStrokesAlongSegment(Point from, Point to)
        {
            var hits = new StrokeCollection();
            var delta = to - from;
            var steps = Math.Max(1, (int)Math.Ceiling(delta.Length / 4.0));

            List<FilledGlyphStroke> glyphCandidates = null;
            if (inkCanvas?.Strokes != null)
            {
                Rect segBounds = new Rect(from, to);
                segBounds.Inflate(3.0, 3.0);
                for (int s = 0; s < inkCanvas.Strokes.Count; s++)
                {
                    if (inkCanvas.Strokes[s] is FilledGlyphStroke glyph
                        && glyph.GlyphGeometry != null
                        && glyph.GetBounds().IntersectsWith(segBounds))
                    {
                        (glyphCandidates ??= new List<FilledGlyphStroke>()).Add(glyph);
                    }
                }
            }

            for (int i = 1; i <= steps; i++)
            {
                var point = from + delta * ((double)i / steps);
                try
                {
                    foreach (Stroke stroke in inkCanvas.Strokes.HitTest(point, 1.0))
                    {
                        // FilledGlyphStroke 使用真实填充几何命中，避免划过面积擦镂空孔洞时误删。
                        if (stroke is FilledGlyphStroke)
                            continue;
                        if (!hits.Contains(stroke))
                            hits.Add(stroke);
                    }
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                if (glyphCandidates != null)
                {
                    for (int g = 0; g < glyphCandidates.Count; g++)
                    {
                        var glyph = glyphCandidates[g];
                        if (hits.Contains(glyph)) continue;
                        try
                        {
                            if (glyph.GlyphGeometry.FillContains(point, 2.0, ToleranceType.Absolute))
                                hits.Add(glyph);
                        }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    }
                }
            }

            if (hits.Count > 0) MarkStrokesForLineErase(hits);
        }

        private void MarkStrokesForLineErase(StrokeCollection hits)
        {
            if (hits == null || hits.Count == 0) return;
            _pendingLineEraseSet ??= new HashSet<Stroke>();
            _pendingLineEraseStrokes ??= new List<Stroke>();
            _pendingLineEraseVisuals ??= new List<DrawingVisual>();

            bool useGpuPreview = _pendingLineEraseStrokes.Count > 0
                ? _lineEraseUsesGpuPreview
                : _gpuInkHost?.IsActive == true;

            var added = false;
            foreach (Stroke stroke in hits)
            {
                if (stroke == null || _pendingLineEraseSet.Contains(stroke)) continue;
                if (stroke.ContainsPropertyData(FrozenStrokePropertyGuid)) continue;
                if (UInkConversion.IsLogicalEraser(stroke)) continue;

                if (useGpuPreview)
                {
                    if (!inkCanvas.Strokes.Contains(stroke)) continue;
                    _pendingLineEraseSet.Add(stroke);
                    _pendingLineEraseStrokes.Add(stroke);
                    added = true;
                    continue;
                }

                var previousCommitType = _currentCommitType;
                _currentCommitType = CommitReason.CodeInput;
                try
                {
                    // WPF 回退路径：从画布摘下后由 StrokeErasePreviewLayer 半透明显示。
                    inkCanvas.Strokes.Remove(stroke);
                }
                finally
                {
                    _currentCommitType = previousCommitType;
                }
                if (inkCanvas.Strokes.Contains(stroke)) continue;

                _pendingLineEraseSet.Add(stroke);
                _pendingLineEraseStrokes.Add(stroke);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    stroke.Draw(dc);
                _pendingLineEraseVisuals.Add(visual);
                added = true;
            }

            if (!added) return;
            if (useGpuPreview)
            {
                _lineEraseUsesGpuPreview = true;
                _gpuInkHost?.SetLineErasePreviewStrokes(_pendingLineEraseSet, 0.42f, flushImmediately: true);
                SetLiveInkLayersOccludedByLinePreview(true);
                return;
            }

            if (_strokeErasePreviewLayer == null) return;
            foreach (var visual in _pendingLineEraseVisuals)
                if (!_strokeErasePreviewLayer.Visuals.Contains(visual))
                    _strokeErasePreviewLayer.AddVisual(visual);
            _strokeErasePreviewLayer.Visibility = Visibility.Visible;
            SetLiveInkLayersOccludedByLinePreview(true);
        }

        /// <summary>抬手/手势接管后真正删除线擦预览，并合并成一条撤销记录。</summary>
        private void FinalizePendingLineErase()
        {
            if (_pendingLineEraseStrokes == null || _pendingLineEraseStrokes.Count == 0)
            {
                _pendingLineEraseSet?.Clear();
                ClearLineErasePreview();
                return;
            }

            bool wasGpuPreview = _lineEraseUsesGpuPreview;
            var pending = new List<Stroke>(_pendingLineEraseStrokes);
            _pendingLineEraseStrokes.Clear();
            _pendingLineEraseSet?.Clear();

            StrokeCollection erasedStrokes;
            if (wasGpuPreview)
            {
                erasedStrokes = new StrokeCollection();
                for (int i = 0; i < pending.Count; i++)
                {
                    if (inkCanvas?.Strokes?.Contains(pending[i]) == true)
                        erasedStrokes.Add(pending[i]);
                }

                _lineEraseUsesGpuPreview = false;
                var previousCommitType = _currentCommitType;
                _currentCommitType = CommitReason.CodeInput;
                _gpuInkHost?.BeginBatchUpdate();
                try
                {
                    if (erasedStrokes.Count > 0)
                        inkCanvas.Strokes.Remove(erasedStrokes);
                    _gpuInkHost?.ClearLineErasePreviewStrokes(flushImmediately: false);
                }
                finally
                {
                    _currentCommitType = previousCommitType;
                    _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                }
                ClearLineErasePreview();
                if (erasedStrokes.Count == 0) return;
            }
            else
            {
                erasedStrokes = new StrokeCollection(pending);
                ClearLineErasePreview();
            }

            timeMachine.CommitStrokeEraseHistory(erasedStrokes);
            MarkCurrentPageInkChanged();
        }

        private void ClearLineErasePreview()
        {
            _lineEraseUsesGpuPreview = false;
            _gpuInkHost?.ClearLineErasePreviewStrokes(flushImmediately: true);
            _pendingLineEraseVisuals?.Clear();
            SetLiveInkLayersOccludedByLinePreview(false);
            if (_strokeErasePreviewLayer != null)
            {
                _strokeErasePreviewLayer.Clear();
                _strokeErasePreviewLayer.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 普通手写笔迹可能经过实时墨迹层或多线程墨迹层（Z=900/901），
        /// 这些层若残留同位置的完整副本，会盖住或叠实半透明预览，使墨迹看起来直接消失。
        /// 线擦预览期间临时隐藏这两层，结束后恢复。
        /// </summary>
        private void SetLiveInkLayersOccludedByLinePreview(bool occluded)
        {
            var visibility = occluded ? Visibility.Collapsed : Visibility.Visible;
            if (RealtimeInkLayer != null) RealtimeInkLayer.Visibility = visibility;
            if (MultithreadedInkLayer != null) MultithreadedInkLayer.Visibility = visibility;
        }

        /// <summary>
        /// Editable SVG scenes are represented as ordinary InkCanvas children rather than ink strokes.
        /// Apply the same eraser footprint to them, deleting only the independently inserted row/line/shape hit.
        /// </summary>
        private void EraseSecAgentSceneElementsAt(Point point)
        {
            if (inkCanvas == null) return;
            var halfWidth = Math.Max(5, eraserWidth / 2);
            var halfHeight = isEraserCircleShape ? halfWidth : Math.Max(5, eraserWidth * 56 / 38 / 2);
            var eraserBounds = new Rect(point.X - halfWidth, point.Y - halfHeight, halfWidth * 2, halfHeight * 2);
            var candidates = EnumerateSecAgentEditableSceneElements()
                .Where(element => IsSecAgentSceneHit(element, point, eraserBounds))
                .ToArray();
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
            {
                foreach (var candidate in candidates)
                {
                    EraseSecAgentSceneArea(candidate, eraserBounds);
                }
                return;
            }

            RemoveSecAgentSceneElements(candidates, true);
        }

        private bool EraseSecAgentSceneArea(FrameworkElement element, Rect canvasRectangle)
        {
            try
            {
                var owner = GetSecAgentHistoryOwner(element);
                string before = null;
                var firstOwnerEdit = owner != null && !_secAgentEraseInitialStates.TryGetValue(owner, out before);
                if (firstOwnerEdit)
                {
                    before = ReadSecAgentState(owner);
                    if (!string.IsNullOrWhiteSpace(before))
                        _secAgentEraseInitialStates[owner] = before;
                }
                var inverse = element.TransformToAncestor(inkCanvas).Inverse;
                if (inverse is null) return false;
                var localRectangle = inverse.TransformBounds(canvasRectangle);
                var method = element.GetType().GetMethod("EraseLocalRect", new[] { typeof(Rect), typeof(double) });
                if (method is null)
                {
                    return false;
                }
                if (method.Invoke(element, new object[] { localRectangle, 4d }) is not bool changed || !changed)
                {
                    // Area erasing is allowed to make no change when the transformed
                    // rectangle only overlaps the element's coarse bounds. Never turn this
                    // into whole-row deletion; that semantic belongs to line erasing.
                    return false;
                }

                var hasContent = element.GetType().GetProperty("HasVisualContent")?.GetValue(element) is bool value && value;
                if (!hasContent)
                    RemoveSecAgentSceneElements(new[] { element }, false);
                else
                    MarkCurrentPageInkChanged();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void CommitPendingSecAgentEraseHistory()
        {
            foreach (var pair in _secAgentEraseInitialStates.ToArray())
            {
                var after = ReadSecAgentState(pair.Key);
                if (!string.IsNullOrWhiteSpace(after) && !string.Equals(pair.Value, after, StringComparison.Ordinal))
                    timeMachine.CommitElementEditHistory(pair.Key, pair.Value, after);

                // Group serialization materializes deferred partial erases. Remove an empty
                // group only after its final serialized state has been captured for undo.
                if (IsSecAgentEditableSceneGroup(pair.Key) && !HasSecAgentSceneElements(pair.Key))
                    RemoveSecAgentSceneElements(new[] { pair.Key }, false);
            }
            _secAgentEraseInitialStates.Clear();
        }

        private FrameworkElement GetSecAgentHistoryOwner(FrameworkElement element)
        {
            DependencyObject current = element;
            while (current != null)
            {
                if (current is FrameworkElement framework && IsSecAgentEditableSceneGroup(framework))
                    return framework;
                current = VisualTreeHelper.GetParent(current);
            }
            return element;
        }

        private static string ReadSecAgentState(FrameworkElement element)
        {
            if (element == null) return null;
            var materialize = element.GetType().GetMethod("CommitPendingAreaErase", Type.EmptyTypes);
            materialize?.Invoke(element, null);
            var property = element.GetType().GetProperty("SerializedScene")
                ?? element.GetType().GetProperty("SerializedElement");
            return property?.GetValue(element) as string;
        }

        /// <summary>
        /// The built-in EraseByStroke path only knows about InkCanvas.Strokes and never sees
        /// SvgSceneElement children. These hooks mirror that mode for inserted SVG paths.
        /// </summary>
        internal bool BeginSecAgentStrokeErase(Point point)
        {
            if (inkCanvas?.EditingMode != InkCanvasEditingMode.EraseByStroke) return false;
            _secAgentStrokeEraseActive = true;
            var erased = EraseSecAgentSceneElementAtPoint(point);
            return erased;
        }

        internal bool MoveSecAgentStrokeErase(Point point)
        {
            if (!_secAgentStrokeEraseActive) return false;
            var erased = EraseSecAgentSceneElementAtPoint(point);
            return erased;
        }

        internal void EndSecAgentStrokeErase()
        {
            _secAgentStrokeEraseActive = false;
        }

        private bool EraseSecAgentSceneElementAtPoint(Point point)
        {
            var targets = inkCanvas is null ? null : EnumerateSecAgentEditableSceneElements()
                .Where(element => IsSecAgentScenePointHit(element, point))
                .ToArray();
            if (targets is null || targets.Length == 0) return false;

            // Keep grouped SVG items as one serialized edit. Recording a child removal as a
            // normal top-level ElementInsert history would restore that child outside its
            // SvgSceneGroup on undo, especially when the last child also removes the group.
            var groupedTargets = targets
                .Select(element => new { Element = element, Group = FindSecAgentSceneGroup(element) })
                .Where(item => item.Group != null)
                .GroupBy(item => item.Group)
                .ToArray();
            var groupedStates = groupedTargets
                .Select(group => new
                {
                    Group = group.Key,
                    Before = ReadSecAgentState(group.Key),
                    Elements = group.Select(item => item.Element).ToArray()
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.Before))
                .ToArray();

            var directTargets = targets
                .Where(element => FindSecAgentSceneGroup(element) == null)
                .ToArray();
            RemoveSecAgentSceneElements(directTargets, true);
            foreach (var groupedState in groupedStates)
                RemoveSecAgentSceneElements(groupedState.Elements, false);

            foreach (var groupedState in groupedStates)
            {
                var after = ReadSecAgentState(groupedState.Group);
                if (!string.IsNullOrWhiteSpace(after))
                    timeMachine.CommitElementEditHistory(groupedState.Group, groupedState.Before, after);
            }
            return true;
        }

        private bool IsSecAgentScenePointHit(FrameworkElement element, Point canvasPoint)
        {
            try
            {
                var inverse = element.TransformToAncestor(inkCanvas).Inverse;
                if (inverse is not null)
                {
                    var localPoint = inverse.Transform(canvasPoint);
                    if (InvokeSceneHitTest(element, "HitTestLocalPoint", localPoint, 4d))
                        return true;
                    if (IsSecAgentSceneLocalBoundsHit(element, localPoint, 4d))
                    {
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                // Use the conservative bounds fallback while an element is being laid out.
            }
            return GetSceneElementBounds(element).Contains(canvasPoint);
        }

        private static bool IsSecAgentEditableSceneElement(FrameworkElement element)
        {
            var type = element?.GetType();
            var name = element?.Name;
            return string.Equals(type?.FullName, "Ink_Canvas.SecAgent.Plugin.SvgSceneElement", StringComparison.Ordinal)
                || string.Equals(type?.Name, "SvgSceneElement", StringComparison.Ordinal)
                || (name?.StartsWith("svgscene_", StringComparison.OrdinalIgnoreCase) == true
                    && !name.StartsWith("svgscene_group_", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsSecAgentEditableSceneGroup(FrameworkElement element)
        {
            var type = element?.GetType();
            return string.Equals(type?.FullName, "Ink_Canvas.SecAgent.Plugin.SvgSceneGroup", StringComparison.Ordinal)
                || string.Equals(type?.Name, "SvgSceneGroup", StringComparison.Ordinal)
                || element?.Name?.StartsWith("svgscene_group_", StringComparison.OrdinalIgnoreCase) == true;
        }

        internal bool HasSecAgentSceneElementsOnCanvas()
        {
            return inkCanvas != null && inkCanvas.Children.OfType<FrameworkElement>()
                .Any(element => IsSecAgentEditableSceneElement(element) || IsSecAgentEditableSceneGroup(element));
        }

        private static FrameworkElement FindSecAgentSceneGroup(FrameworkElement element)
        {
            DependencyObject current = element;
            while (current != null)
            {
                if (current is FrameworkElement framework && IsSecAgentEditableSceneGroup(framework))
                    return framework;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private static bool HasSecAgentSceneElements(FrameworkElement group)
        {
            if (group == null) return false;
            var method = group.GetType().GetMethod("GetSceneElements", Type.EmptyTypes);
            if (method?.Invoke(group, null) is not System.Collections.IEnumerable children)
                return false;

            foreach (var child in children)
                if (child is FrameworkElement framework && IsSecAgentEditableSceneElement(framework))
                    return true;
            return false;
        }

        private IEnumerable<FrameworkElement> EnumerateSecAgentEditableSceneElements()
        {
            if (inkCanvas == null) yield break;
            foreach (var child in inkCanvas.Children.OfType<FrameworkElement>())
            {
                if (IsSecAgentEditableSceneElement(child))
                {
                    yield return child;
                    continue;
                }

                if (!IsSecAgentEditableSceneGroup(child)) continue;
                var method = child.GetType().GetMethod("GetSceneElements", Type.EmptyTypes);
                if (method?.Invoke(child, null) is not System.Collections.IEnumerable nested) continue;
                foreach (var item in nested)
                    if (item is FrameworkElement element && IsSecAgentEditableSceneElement(element))
                        yield return element;
            }
        }

        private bool IsSecAgentSceneHit(FrameworkElement element, Point canvasPoint, Rect canvasRect)
        {
            try
            {
                var toCanvas = element.TransformToAncestor(inkCanvas);
                var inverse = toCanvas.Inverse;
                if (inverse is not null)
                {
                    var localPoint = inverse.Transform(canvasPoint);
                    if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                    {
                        if (InvokeSceneHitTest(element, "HitTestLocalPoint", localPoint, 4d))
                            return true;
                        if (IsSecAgentSceneLocalBoundsHit(element, localPoint, 4d))
                        {
                            return true;
                        }
                        return false;
                    }

                    var localRect = inverse.TransformBounds(canvasRect);
                    if (InvokeSceneRectTest(element, "IntersectsLocalRect", localRect, 4d))
                        return true;
                    if (IsSecAgentSceneLocalBoundsHit(element, localRect, 4d))
                    {
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                // Fall through to the conservative layout-bounds check for elements that are
                // not measured yet or have an unavailable transform during page transitions.
            }
            return canvasRect.IntersectsWith(GetSceneElementBounds(element));
        }

        private static bool InvokeSceneHitTest(FrameworkElement element, string methodName, Point point, double tolerance)
        {
            var method = element.GetType().GetMethod(methodName, new[] { typeof(Point), typeof(double) });
            return method?.Invoke(element, new object[] { point, tolerance }) is bool result && result;
        }

        private static bool InvokeSceneRectTest(FrameworkElement element, string methodName, Rect rectangle, double tolerance)
        {
            var method = element.GetType().GetMethod(methodName, new[] { typeof(Rect), typeof(double) });
            return method?.Invoke(element, new object[] { rectangle, tolerance }) is bool result && result;
        }

        private static bool IsSecAgentSceneLocalBoundsHit(FrameworkElement element, Point localPoint, double tolerance)
            => GetSecAgentSceneLocalBounds(element, tolerance).Contains(localPoint);

        private static bool IsSecAgentSceneLocalBoundsHit(FrameworkElement element, Rect localRectangle, double tolerance)
            => !localRectangle.IsEmpty && GetSecAgentSceneLocalBounds(element, tolerance).IntersectsWith(localRectangle);

        private static Rect GetSecAgentSceneLocalBounds(FrameworkElement element, double tolerance)
        {
            var width = element?.ActualWidth > 0 ? element.ActualWidth : element?.Width ?? 0;
            var height = element?.ActualHeight > 0 ? element.ActualHeight : element?.Height ?? 0;
            var bounds = new Rect(0, 0, Math.Max(1, width), Math.Max(1, height));
            bounds.Inflate(Math.Max(0, tolerance), Math.Max(0, tolerance));
            return bounds;
        }

        private void RemoveSecAgentSceneElements(IEnumerable<FrameworkElement> elements, bool recordHistory)
        {
            var targets = elements?.Where(element => element != null).Distinct().ToArray();
            if (targets is null || targets.Length == 0) return;
            foreach (var target in targets)
            {
                var isDirectChild = inkCanvas.Children.Contains(target);
                var parentPanel = target.Parent as Panel;
                var ownerGroup = FindSecAgentSceneGroup(target);
                if (!isDirectChild && parentPanel is null) continue;
                if (ReferenceEquals(currentSelectedElement, target))
                {
                    UnselectElement(currentSelectedElement);
                    currentSelectedElement = null;
                }
                if (recordHistory) timeMachine.CommitElementRemoveHistory(target);
                if (isDirectChild)
                    inkCanvas.Children.Remove(target);
                else
                    parentPanel.Children.Remove(target);

                // A scene element normally lives inside the group's private Canvas, so the
                // immediate parent is not the group itself. Remove the outer group as soon as
                // its last visible child is gone; otherwise an empty transparent hit box would
                // remain on the whiteboard and continue intercepting selection/eraser input.
                if (ownerGroup is not null && !HasSecAgentSceneElements(ownerGroup))
                {
                    if (ReferenceEquals(currentSelectedElement, ownerGroup))
                    {
                        UnselectElement(currentSelectedElement);
                        currentSelectedElement = null;
                    }
                    if (recordHistory) timeMachine.CommitElementRemoveHistory(ownerGroup);
                    if (inkCanvas.Children.Contains(ownerGroup))
                        inkCanvas.Children.Remove(ownerGroup);
                }
            }
            MarkCurrentPageInkChanged();
        }

        /// <summary>
        /// Removes editable SecAgent scene items when the canvas is cleared. These items live in
        /// InkCanvas.Children, so clearing InkCanvas.Strokes alone cannot remove them.
        /// </summary>
        private void ClearSecAgentSceneElements()
        {
            if (inkCanvas == null) return;
            var targets = inkCanvas.Children.OfType<FrameworkElement>()
                .Where(element => IsSecAgentEditableSceneElement(element) || IsSecAgentEditableSceneGroup(element))
                .ToArray();
            RemoveSecAgentSceneElements(targets, false);
            // A selection/host integration can temporarily reparent an inserted item. Remove
            // any remaining direct scene child as a final invariant for toolbar clear actions.
            foreach (var child in inkCanvas.Children.OfType<FrameworkElement>().ToArray())
            {
                if (IsSecAgentEditableSceneElement(child) || IsSecAgentEditableSceneGroup(child))
                    inkCanvas.Children.Remove(child);
            }
        }

        private Rect GetSceneElementBounds(FrameworkElement element)
        {
            var width = !double.IsNaN(element.ActualWidth) && element.ActualWidth > 0 ? element.ActualWidth : element.Width;
            var height = !double.IsNaN(element.ActualHeight) && element.ActualHeight > 0 ? element.ActualHeight : element.Height;
            var localBounds = new Rect(0, 0, Math.Max(1, width), Math.Max(1, height));
            try { return element.TransformToAncestor(inkCanvas).TransformBounds(localBounds); }
            catch
            {
                var left = InkCanvas.GetLeft(element);
                var top = InkCanvas.GetTop(element);
                return new Rect(double.IsNaN(left) ? 0 : left, double.IsNaN(top) ? 0 : top, localBounds.Width, localBounds.Height);
            }
        }

        /// <summary>
        /// 橡皮擦几何碰撞事件处理
        /// </summary>
        private void EraserGeometry_StrokeHit(object sender, StrokeHitEventArgs args)
        {
            // 多指同时擦除时，另一个命中器可能已经改写了这条笔迹。
            if (args.HitStroke == null || !inkCanvas.Strokes.Contains(args.HitStroke)) return;

            StrokeCollection eraseResult = args.GetPointEraseResults();
            StrokeCollection strokesToReplace = new StrokeCollection { args.HitStroke };

            // 过滤锁定的笔画
            var filtered_2replace = strokesToReplace.Where(stroke => !stroke.ContainsPropertyData(FrozenStrokePropertyGuid));
            var filtered2Replace = filtered_2replace as Stroke[] ?? filtered_2replace.ToArray();
            if (!filtered2Replace.Any()) return;

            var filtered_result = eraseResult.Where(stroke => !stroke.ContainsPropertyData(FrozenStrokePropertyGuid));
            var filteredResult = filtered_result as Stroke[] ?? filtered_result.ToArray();

            // 替换或删除笔画
            if (filteredResult.Any())
            {
                inkCanvas.Strokes.Replace(new StrokeCollection(filtered2Replace), new StrokeCollection(filteredResult));
            }
            else
            {
                inkCanvas.Strokes.Remove(new StrokeCollection(filtered2Replace));
            }
        }

        /// <summary>
        /// 启用橡皮擦覆盖层
        /// </summary>
        public void EnableEraserOverlay()
        {
            if (IsExternalAnnotationActive) { DisableEraserOverlay(); return; }
            // An inserted SVG is selected immediately after insertion. Its image-style
            // selection overlay is a sibling above EraserOverlayCanvas and would otherwise
            // consume the pointer before the area eraser can receive it.
            if (currentSelectedElement != null)
            {
                currentSelectedElement.ReleaseMouseCapture();
                UnselectElement(currentSelectedElement);
                currentSelectedElement = null;
            }

            EnsureEraserOverlayReferences();
            if (eraserFeedback != null && eraserFeedback.Source == null)
                UpdateEraserStyle();

            if (eraserOverlayCanvas != null)
            {
                // ScreenChromeWindow 是 WS_EX_LAYERED 分层窗口，背景必须 alpha >= 1 (#01000000)
                // 才能在 OS 命中测试中拦截指针事件，否则输入会直接穿透到主窗 InkCanvas 导致反馈图不显示。
                bool isLineMode = inkCanvas?.EditingMode == InkCanvasEditingMode.EraseByStroke;
                eraserOverlayCanvas.Background = EraserOverlayHitTestBrush;
                eraserOverlayCanvas.IsHitTestVisible = true;
                eraserOverlayCanvas.Visibility = Visibility.Visible;
                eraserOverlayCanvas.Cursor = isLineMode ? Cursors.Arrow : Cursors.None;
                eraserOverlayCanvas.ForceCursor = !isLineMode;
                if (isLineMode)
                    HideAreaEraserHoverFeedback();
            }

            // 开启全屏 #01000000 橡皮覆盖层后，必须确保浮动工具栏与侧边栏位于 ScreenChromeWindow 之上，
            // 否则移到工具栏上会被橡皮覆盖层整屏拦住而点不到按钮。
            EnsureToolbarAboveScreenChrome();
        }

        /// <summary>
        /// 在绕过 EditingModeChanged 的保护性恢复路径后，按最终编辑模式重新同步橡皮覆盖层。
        /// 线擦/面积擦必须由覆盖层接管，否则触摸会落到 WPF 原生线擦并绕过半透明预览。
        /// </summary>
        private void SyncEraserOverlayForCurrentEditingMode()
        {
            EnsureEraserOverlayReferences();
            if (inkCanvas == null || eraserOverlayCanvas == null) return;

            bool shouldEnable = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                    && !_isVideoPresenterSpecialMode);
            if (shouldEnable)
            {
                EnableEraserOverlay();
                return;
            }

            DisableEraserOverlay();
        }

        /// <summary>
        /// 禁用橡皮擦覆盖层
        /// </summary>
        public void DisableEraserOverlay()
        {
            // 切工具可能发生在指针抬起之前：先结束所有指针擦除，
            // 已划过的线擦预览在这里真正删除并写入撤销记录。
            EndAllEraserPointers();
            ReleaseNonOwnedCanvasGestureContacts();

            // 禁用时同步清除悬停反馈与残留捕获。
            _eraserHoverActive = false;
            EnsureEraserOverlayReferences();
            if (eraserOverlayCanvas != null)
            {
                InputCaptureHelper.ReleaseOwnedCaptures(eraserOverlayCanvas);
                eraserOverlayCanvas.Background = Brushes.Transparent;
                eraserOverlayCanvas.IsHitTestVisible = false;
                eraserOverlayCanvas.ForceCursor = false;
                eraserOverlayCanvas.Visibility = Visibility.Collapsed;
            }

            // 重置橡皮擦状态
            if (isUsingGeometryEraser)
            {
                isUsingGeometryEraser = false;
                if (_geometryEraserUsesLiveGpu)
                {
                    var palmSamples = _geometryEraserSamples;
                    bool palmIsCircle = _geometryEraserIsCircle;
                    _geometryEraserUsesLiveGpu = false;
                    _geometryEraserSamples = null;
                    _geometryEraserLiveStrokes = null;
                    if (palmSamples != null && palmSamples.Count > 0)
                        CommitLiveGpuAreaEraseBatch(new[] { (palmSamples, palmIsCircle) });
                    else
                        SyncLiveGpuAreaEraserOverlay();
                }
                if (hitTester != null)
                {
                    hitTester.EndHitTesting();
                    hitTester = null;
                }
            }

            // 隐藏橡皮擦反馈
            if (eraserFeedback != null)
            {
                eraserFeedback.Visibility = Visibility.Collapsed;
            }

            // A tool switch can disable the overlay before PointerUp is delivered. Commit
            // pending SVG scene snapshots here as well, otherwise the visual erase remains
            // but its initial state never enters the undo/redo history.
            var pendingSceneHistoryCount = _secAgentEraseInitialStates.Count;
            if (pendingSceneHistoryCount > 0)
            {
                CommitPendingSecAgentEraseHistory();
            }

            CommitPendingGeometryEraseHistory();
        }

        /// <summary>
        /// 更新橡皮擦尺寸
        /// </summary>
        public void UpdateEraserSize()
        {
            isEraserCircleShape = Settings.Canvas.EraserShapeType == 0;
            eraserWidth = EraserSizeCalculator.GetPresetWidthDip(
                Settings.Canvas.EraserSize,
                isEraserCircleShape);

            // 更新橡皮擦样式
            UpdateEraserStyle();
        }

        /// <summary>
        /// 切换橡皮擦形状
        /// </summary>
        public void ToggleEraserShape()
        {
            isEraserCircleShape = !isEraserCircleShape;
            Settings.Canvas.EraserShapeType = isEraserCircleShape ? 0 : 1;
            UpdateEraserStyle();
        }

        /// <summary>
        /// 切换橡皮擦模式
        /// </summary>
        public void ToggleEraserMode()
        {
            isUsingStrokesEraser = !isUsingStrokesEraser;
        }

        /// <summary>
        /// 应用橡皮擦形状到InkCanvas
        /// </summary>
        public void ApplyAdvancedEraserShape()
        {
            try
            {
                // 更新橡皮擦尺寸
                UpdateEraserSize();

                // 创建橡皮擦形状
                StylusShape eraserShape;
                if (isEraserCircleShape)
                {
                    eraserShape = new EllipseStylusShape(eraserWidth, eraserWidth);
                }
                else
                {
                    var height = eraserWidth * 56 / 38;
                    eraserShape = new RectangleStylusShape(eraserWidth, height);
                }

                // 应用到InkCanvas
                inkCanvas.EraserShape = eraserShape;

                Trace.WriteLine($"Eraser: Applied shape - Size: {eraserWidth}, Circle: {isEraserCircleShape}");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Eraser: Error applying shape - {ex.Message}");
            }
        }

        /// <summary>
        /// 获取橡皮擦状态信息
        /// </summary>
        public string GetEraserStatusInfo()
        {
            return $"橡皮擦状态:\n" +
                   $"- 激活: {isUsingGeometryEraser}\n" +
                   $"- 尺寸: {eraserWidth:F1}\n" +
                   $"- 形状: {(isEraserCircleShape ? "圆形" : "矩形")}\n" +
                   $"- 模式: {(isUsingStrokesEraser ? "笔画" : FloatingBarStrings.FloatingBar_Geometry)}";
        }
    }
}
