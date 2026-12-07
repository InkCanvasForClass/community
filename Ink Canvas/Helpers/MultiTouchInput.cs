using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    public class VisualCanvas : FrameworkElement
    {
        private readonly List<DrawingVisual> _visuals = new List<DrawingVisual>();

        protected override Visual GetVisualChild(int index)
        {
            if (index < 0 || index >= _visuals.Count)
                throw new ArgumentOutOfRangeException(nameof(index));
            return _visuals[index];
        }

        protected override int VisualChildrenCount => _visuals.Count;

        public VisualCanvas()
        {
            // Avoid parent BitmapCache while active drawing is mutated every frame.
            // It can force expensive full-subtree recache during touch ink.
            CacheMode = null;

            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
            RenderOptions.SetCachingHint(this, CachingHint.Unspecified);
        }

        public void AddVisual(DrawingVisual visual)
        {
            if (visual == null) return;
            _visuals.Add(visual);
            AddVisualChild(visual);
        }

        public void RemoveVisual(DrawingVisual visual)
        {
            if (visual == null) return;
            if (!_visuals.Remove(visual)) return;
            RemoveVisualChild(visual);
        }

        public void Clear()
        {
            foreach (var visual in _visuals)
            {
                RemoveVisualChild(visual);
            }
            _visuals.Clear();
        }

        public IReadOnlyList<DrawingVisual> Visuals => _visuals;
    }

    /// <summary>
    /// 用于显示笔迹的类
    /// </summary>
    public class StrokeVisual
    {
        private int _lastCommittedPointCount = 0;
        private int _lastRenderedPointCount = -1;
        private const int COMMIT_POINT_THRESHOLD = 48;
        private DrawingVisual _activeVisual;
        private DrawingVisual _tipVisual;
        private StylusPoint? _previewTip;
        private VisualCanvas _visualCanvas;
        private readonly Dictionary<Color, SolidColorBrush> _brushCache =
            new Dictionary<Color, SolidColorBrush>();
        // Pressure changes can produce a nearly unique floating-point width for every segment.
        // Quantize to 1/16 DIP so nearby widths reuse the same frozen Pen during multi-touch drawing.
        private const double PenThicknessQuantization = 16.0;
        private readonly Dictionary<(Color Color, int ThicknessSixteenths), Pen> _activePenCache =
            new Dictionary<(Color Color, int ThicknessSixteenths), Pen>();
        private readonly Action _dispatcherProbeAction;
        private DispatcherOperation _dispatcherProbeOperation;
        private long _dispatcherProbeStartedAt;
        private double _dispatcherProbeDelayMs;

        /// <summary>
        ///     创建显示笔迹的类
        /// </summary>
        public StrokeVisual() : this(new DrawingAttributes
        {
            Color = Colors.Red,
            //FitToCurve = true,
            Width = 3,
            Height = 3
        })
        {
        }

        /// <summary>
        /// 创建显示笔迹的类
        /// </summary>
        /// <param name="drawingAttributes"></param>
        public StrokeVisual(DrawingAttributes drawingAttributes)
        {
            _drawingAttributes = drawingAttributes;
            _dispatcherProbeAction = CompleteDispatcherProbe;
        }

        /// <summary>
        /// 设置或获取显示的笔迹
        /// </summary>
        public Stroke Stroke { set; get; }

        internal int PointCount => Stroke?.StylusPoints.Count ?? 0;
        internal int ActivePointCount => Math.Max(0, PointCount - _lastCommittedPointCount);
        internal int LastCommittedPointCount => _lastCommittedPointCount;

        internal Dispatcher Dispatcher => _visualCanvas?.Dispatcher;

        internal void BeginDispatcherProbe(long startedAt)
        {
            if (_dispatcherProbeOperation?.Status == DispatcherOperationStatus.Pending)
                _dispatcherProbeOperation.Abort();
            _dispatcherProbeStartedAt = startedAt;
            _dispatcherProbeDelayMs = 0;
            _dispatcherProbeOperation = Dispatcher?.BeginInvoke(
                DispatcherPriority.Render,
                _dispatcherProbeAction);
        }

        internal double DispatcherProbeDelayMs => _dispatcherProbeDelayMs;

        private void CompleteDispatcherProbe()
        {
            var startedAt = _dispatcherProbeStartedAt;
            if (startedAt != 0L)
                _dispatcherProbeDelayMs = (Stopwatch.GetTimestamp() - startedAt) * 1000.0 / Stopwatch.Frequency;
        }

        internal void InvalidateVisual()
        {
            _visualCanvas?.InvalidateVisual();
        }

        /// <summary>
        /// 设置关联的VisualCanvas
        /// </summary>
        public void SetVisualCanvas(VisualCanvas visualCanvas)
        {
            _visualCanvas = visualCanvas;
        }

        /// <summary>
        /// 在笔迹中添加点
        /// </summary>
        /// <param name="point"></param>
        public void Add(StylusPoint point)
        {
            if (Stroke == null)
            {
                var collection = new StylusPointCollection { point };
                Stroke = new Stroke(collection) { DrawingAttributes = _drawingAttributes };
            }
            else
            {
                Stroke.StylusPoints.Add(point);
            }
        }

        internal void SetPreviewTip(StylusPoint? point) => _previewTip = point;

        internal void CommitPreviewTip()
        {
            if (_previewTip is StylusPoint point && Stroke?.StylusPoints.Count > 0)
            {
                var last = Stroke.StylusPoints[Stroke.StylusPoints.Count - 1];
                if (last.X != point.X || last.Y != point.Y || last.PressureFactor != point.PressureFactor) Add(point);
            }
            _previewTip = null;
        }

        private void DrawPreviewTip()
        {
            if (_tipVisual == null && !_previewTip.HasValue) return;
            if (_tipVisual == null)
            {
                _tipVisual = CreateDrawingVisual();
                _visualCanvas.AddVisual(_tipVisual);
            }
            using var drawing = _tipVisual.RenderOpen();
            if (_previewTip is not StylusPoint tip || Stroke.StylusPoints.Count == 0) return;
            var last = Stroke.StylusPoints[Stroke.StylusPoints.Count - 1];
            if (last.X == tip.X && last.Y == tip.Y) return;
            var attributes = Stroke.DrawingAttributes;
            double width = Math.Max(.35, attributes.Width * (PressureToVisualScale(last.PressureFactor, attributes.IgnorePressure)
                + PressureToVisualScale(tip.PressureFactor, attributes.IgnorePressure)) / 2);
            drawing.DrawLine(GetPen(attributes.Color, width), new Point(last.X, last.Y), new Point(tip.X, tip.Y));
        }

        /// <summary>
        /// 绘制点段到新的DrawingVisual
        /// </summary>
        private static double PressureToVisualScale(float pressureFactor, bool ignorePressure)
        {
            if (ignorePressure)
                return 1.0;
            // 与 WPF 墨迹观感接近：0.5 为标称，压低变细、抬高变粗（预览此前固定 Pen 宽，等同忽略压感）
            return Math.Max(0.22, Math.Min(2.1, 0.42 + 1.16 * pressureFactor));
        }

        private SolidColorBrush GetBrush(Color color)
        {
            if (_brushCache.TryGetValue(color, out var brush))
                return brush;

            brush = new SolidColorBrush(color);
            if (brush.CanFreeze)
                brush.Freeze();
            _brushCache[color] = brush;
            return brush;
        }

        private Pen GetPen(Color color, double thickness)
        {
            var thicknessSixteenths = Math.Max(
                1,
                (int)Math.Round(thickness * PenThicknessQuantization));
            var key = (color, thicknessSixteenths);
            if (_activePenCache.TryGetValue(key, out var pen))
                return pen;

            var quantizedThickness = thicknessSixteenths / PenThicknessQuantization;
            pen = new Pen(GetBrush(color), quantizedThickness)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            if (pen.CanFreeze)
                pen.Freeze();
            if (_activePenCache.Count >= 128) _activePenCache.Clear();
            _activePenCache[key] = pen;
            return pen;
        }

        private DrawingVisual CreateDrawingVisual()
        {
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(visual, EdgeMode.Aliased);
            RenderOptions.SetCachingHint(visual, CachingHint.Unspecified);
            return visual;
        }

        private void DrawSegment(DrawingVisual visual, int startIndex, int endIndex)
        {
            if (Stroke == null || Stroke.StylusPoints.Count == 0 || visual == null) return;
            if (startIndex >= endIndex || startIndex < 0 || endIndex > Stroke.StylusPoints.Count) return;

            var points = Stroke.StylusPoints;
            var drawingAttributes = Stroke.DrawingAttributes;
            var ignorePressure = drawingAttributes.IgnorePressure;

            using (var dc = visual.RenderOpen())
            {
                if (endIndex - startIndex >= 2)
                {
                    // Adjacent segments share a point: carry its pressure scale forward
                    // instead of recalculating it for both sides of every segment.
                    var previousScale = PressureToVisualScale(points[startIndex].PressureFactor, ignorePressure);
                    for (int i = startIndex; i < endIndex - 1 && i < points.Count - 1; i++)
                    {
                        var nextPointIndex = i + 1;
                        var nextScale = PressureToVisualScale(points[nextPointIndex].PressureFactor, ignorePressure);
                        var startPoint = new Point(points[i].X, points[i].Y);
                        var endPoint = new Point(points[nextPointIndex].X, points[nextPointIndex].Y);
                        var thickness = Math.Max(0.35, drawingAttributes.Width * (previousScale + nextScale) / 2.0);
                        dc.DrawLine(GetPen(drawingAttributes.Color, thickness), startPoint, endPoint);
                        previousScale = nextScale;
                    }
                }
                else if (endIndex - startIndex == 1 && startIndex < points.Count)
                {
                    var point = points[startIndex];
                    var s = PressureToVisualScale(point.PressureFactor, ignorePressure);
                    dc.DrawEllipse(GetBrush(drawingAttributes.Color), null, new Point(point.X, point.Y),
                        drawingAttributes.Width * s / 2, drawingAttributes.Height * s / 2);
                }
            }
        }

        private void CommitActiveVisual(int currentPointCount)
        {
            if (_activeVisual == null || currentPointCount <= _lastCommittedPointCount + 1)
                return;

            _lastCommittedPointCount = currentPointCount;
            _activeVisual = null;
            // Keep the per-stroke frozen Pen cache across visual commits.
            // Long strokes are split into DrawingVisuals, but pressure values
            // commonly revisit the same quantized widths. Clearing here would
            // recreate those Pens every COMMIT_POINT_THRESHOLD points.
        }

        /// <summary>
        /// 重新画出笔迹
        /// </summary>
        public void Redraw(bool forceRedraw = false)
        {
            // 任何路径(旧 WPF 墨迹/新湿墨提交)走到这里都算一帧"墨迹入帧",
            // HUD 用此计数得到墨迹帧率。放在最前面,即使 Stroke/_visualCanvas 为 null
            // 也能保证每次进入 Redraw 入口就 +1(笔迹开始建立时 _visualCanvas 可能尚未挂载)。
            RealtimeInkFrameScheduler.RecordInkTick();

            if (Stroke == null || _visualCanvas == null) return;

            var currentPointCount = Stroke.StylusPoints.Count;
            if (currentPointCount == 0) return;

            // Duplicate requests can arrive while this stroke's point set is unchanged.
            // Avoid reopening the DrawingVisual and replaying all active segments.
            // ForceRedraw bypasses this guard for same-count point replacements.
            if (!forceRedraw && currentPointCount == _lastRenderedPointCount)
                return;

            var startedAt = RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled ? Stopwatch.GetTimestamp() : 0L;
            var gen0CollectionCountStart = startedAt != 0L ? GC.CollectionCount(0) : -1;
            var gen1CollectionCountStart = startedAt != 0L ? GC.CollectionCount(1) : -1;
            var gen2CollectionCountStart = startedAt != 0L ? GC.CollectionCount(2) : -1;
            var committed = false;
            try
            {
                if (_activeVisual == null)
                {
                    _activeVisual = CreateDrawingVisual();
                    _visualCanvas.AddVisual(_activeVisual);
                }

                var activeStartIndex = _lastCommittedPointCount == 0 ? 0 : _lastCommittedPointCount - 1;
                DrawSegment(_activeVisual, activeStartIndex, currentPointCount);
                _lastRenderedPointCount = currentPointCount;

                if (currentPointCount - _lastCommittedPointCount >= COMMIT_POINT_THRESHOLD)
                {
                    CommitActiveVisual(currentPointCount);
                    committed = true;
                }
                DrawPreviewTip();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally
            {
                if (startedAt != 0L)
                    RealtimeInkPerformanceMonitor.RecordRedraw(
                        this,
                        Stopwatch.GetTimestamp() - startedAt,
                        committed,
                        forceRedraw,
                        gen0CollectionCountStart,
                        gen1CollectionCountStart,
                        gen2CollectionCountStart);
            }
        }

        /// <summary>
        /// 强制重绘。当点数回退（如停顿拉直替换 StylusPoints）时清除全部视觉重建；
        /// 否则只清除活跃区段，保留已提交的视觉缓存。
        /// </summary>
        public void ForceRedraw()
        {
            _previewTip = null;
            if (Stroke == null || _visualCanvas == null) return;

            RealtimeInkFrameScheduler.RecordInkTick();
            RealtimeInkPerformanceMonitor.RecordForceRedraw(this);
            var currentPointCount = Stroke.StylusPoints.Count;

            // 点数回退（笔画被替换/缩短），必须清除全部已提交视觉重建
            if (currentPointCount < _lastCommittedPointCount)
            {
                _visualCanvas.Clear();
                _tipVisual = null;
                _activeVisual = null;
                _activePenCache.Clear();
                _lastCommittedPointCount = 0;
                _lastRenderedPointCount = -1;
            }
            else if (_activeVisual != null)
            {
                _visualCanvas.RemoveVisual(_activeVisual);
                _activeVisual = null;
                _activePenCache.Clear();
            }

            Redraw(true);
        }

        private readonly DrawingAttributes _drawingAttributes;

    }
}
