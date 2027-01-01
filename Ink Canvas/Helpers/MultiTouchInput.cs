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
        private readonly List<Visual> _visuals = new List<Visual>();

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
            // 墨迹必须抗锯齿：Aliased 会让笔迹边缘呈台阶状，多指书写时尤其明显。
            RenderOptions.SetEdgeMode(this, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(this, CachingHint.Unspecified);
        }

        public void AddVisual(Visual visual)
        {
            if (visual == null) return;
            _visuals.Add(visual);
            AddVisualChild(visual);
        }

        public void RemoveVisual(Visual visual)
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

        public IReadOnlyList<Visual> Visuals => _visuals;
    }

    /// <summary>
    /// 用于显示笔迹的类
    /// </summary>
    public class StrokeVisual
    {
        private int _lastCommittedPointCount = 0;
        private int _lastRenderedPointCount = -1;
        private bool _suppressVisualRendering;
        private bool _suppressedVisualCleared;
        private VisualCanvas _visualCanvas;
        private DrawingVisual _predictionVisual;
        private readonly List<Point> _predictionPoints = new List<Point>();
        private bool _predictionDirty;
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

        internal event Action<StrokeVisual> Redrawn;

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
        internal DrawingAttributes DrawingAttributes => Stroke?.DrawingAttributes ?? _drawingAttributes;

        /// <summary>
        /// 标记当前实时采集的是激光笔笔迹：不在常规 WPF VisualCanvas / InkLiveRender /
        /// GPU DComp 覆盖层绘制单层半透明线条，而是实时交给 InkFadeManager 渲染 3 层霓虹发光效果。
        /// </summary>
        public bool IsLaserStroke { get; set; }
        internal IReadOnlyList<Point> PredictionPoints => _predictionPoints;

        /// <summary>
        /// When the DirectComposition live overlay owns wet ink, the WPF visual
        /// layer is skipped and only point collection remains on the UI thread.
        /// </summary>
        public bool SuppressVisualRendering
        {
            get => _suppressVisualRendering;
            set
            {
                if (_suppressVisualRendering == value)
                    return;
                _suppressVisualRendering = value;
                if (value && _visualCanvas != null && !_suppressedVisualCleared)
                {
                    InkLiveRender.ClearStroke(this);
                    _visualCanvas.Clear();
                    _predictionVisual = null;
                    _predictionPoints.Clear();
                    _predictionDirty = false;
                    _suppressedVisualCleared = true;
                }
            }
        }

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
            // DrawingVisual 的内容变更由 RenderOpen 自己精确标脏（新旧内容包围盒）；
            // 以前这里对整块 VisualCanvas 调 InvalidateVisual，会把整个画布范围牵进脏区，
            // 多指远距离书写时两指的脏矩形并集接近整屏，软件合成成本随之暴涨。
            // 因此不再做任何事：保留方法只为兼容调度器调用。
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
                if (IsLaserStroke && !Stroke.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid))
                    Stroke.AddPropertyData(InkFadeManager.LaserRenderModeGuid, true);
            }
            else
            {
                Stroke.StylusPoints.Add(point);
            }
        }

        /// <summary>
        /// 绘制点段到新的DrawingVisual
        /// </summary>
        internal static double PressureToVisualScale(float pressureFactor, bool ignorePressure)
        {
            if (ignorePressure)
                return 1.0;
            // 与 WPF Stroke.GetGeometry() 及 GPU 干墨迹着色器完全一致：0.25 + 1.5 * clamp(p, 0, 1)。
            float clamped = Math.Clamp(pressureFactor, 0f, 1f);
            return 0.25 + 1.5 * clamped;
        }

        /// <summary>
        /// WPF InkCanvas highlighter uses 50% opacity when the configured color is opaque,
        /// while every other color alpha is used as-is. The custom wet renderer must use the
        /// exact same effective color or the stroke visibly pops on pointer-up.
        /// </summary>
        internal static Color ResolveWetInkRenderColor(DrawingAttributes drawingAttributes)
        {
            if (drawingAttributes == null)
                return Colors.Transparent;

            Color color = drawingAttributes.Color;
            if (!drawingAttributes.IsHighlighter || color.A < 255)
                return color;

            return Color.FromArgb(128, color.R, color.G, color.B);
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
            _activePenCache[key] = pen;
            return pen;
        }

        private DrawingVisual CreateDrawingVisual()
        {
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
            // 与 VisualCanvas 保持一致：活跃墨迹抗锯齿，避免笔迹边缘出现台阶。
            RenderOptions.SetEdgeMode(visual, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(visual, CachingHint.Unspecified);
            return visual;
        }

        /// <summary>
        /// 把新增点段交给独立墨水线程绘制（希沃 DynamicRenderer 同构）。
        /// 返回 false 表示墨水线程不可用，调用方需要回退到主线程自绘。
        /// </summary>
        private bool TryRenderToInkThread(int startIndex, int endIndex, bool replace)
        {
            if (!InkLiveRender.Enabled || !InkLiveRender.IsReady) return false;
            if (Stroke == null || _visualCanvas == null) return false;

            var points = Stroke.StylusPoints;
            if (points.Count == 0) return false;
            if (startIndex < 0) startIndex = 0;
            if (endIndex > points.Count) endIndex = points.Count;
            if (startIndex >= endIndex) return true;

            var drawingAttributes = Stroke.DrawingAttributes;
            var ignorePressure = drawingAttributes.IgnorePressure;
            var livePoints = new InkLivePoint[endIndex - startIndex];
            for (var i = startIndex; i < endIndex; i++)
            {
                // Thickness 只在内部几何算法不可用时用于回退绘制，口径与主线程自绘保持一致。
                var scale = PressureToVisualScale(points[i].PressureFactor, ignorePressure);
                livePoints[i - startIndex] = new InkLivePoint
                {
                    X = (float)points[i].X,
                    Y = (float)points[i].Y,
                    Pressure = points[i].PressureFactor,
                    Thickness = Math.Max(0.35, drawingAttributes.Width * scale)
                };
            }

            var wetColor = ResolveWetInkRenderColor(drawingAttributes);
            var style = new InkLiveStrokeStyle
            {
                Color = ToOpaqueRgb(wetColor),
                Opacity = wetColor.A / 255f,
                Width = drawingAttributes.Width,
                Height = drawingAttributes.Height,
                FitToCurve = drawingAttributes.FitToCurve,
                IgnorePressure = ignorePressure,
                IsHighlighter = drawingAttributes.IsHighlighter,
                StylusTipRectangle = drawingAttributes.StylusTip == StylusTip.Rectangle
            };

            return InkLiveRender.Submit(this, livePoints, style, replace);
        }

        private void DrawSegment(DrawingVisual visual, int startIndex, int endIndex)
        {
            if (visual == null) return;
            using (var dc = visual.RenderOpen())
                DrawSegments(dc, startIndex, endIndex);
        }

        private void DrawSegments(DrawingContext dc, int startIndex, int endIndex)
        {
            if (Stroke == null || Stroke.StylusPoints.Count == 0 || dc == null) return;
            if (startIndex >= endIndex || startIndex < 0 || endIndex > Stroke.StylusPoints.Count) return;

            var points = Stroke.StylusPoints;
            var drawingAttributes = Stroke.DrawingAttributes;
            var ignorePressure = drawingAttributes.IgnorePressure;
            var wetColor = ResolveWetInkRenderColor(drawingAttributes);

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
                        dc.DrawLine(GetPen(wetColor, thickness), startPoint, endPoint);
                        previousScale = nextScale;
                    }
                }
                else if (endIndex - startIndex == 1 && startIndex < points.Count)
                {
                    var point = points[startIndex];
                    var s = PressureToVisualScale(point.PressureFactor, ignorePressure);
                    dc.DrawEllipse(GetBrush(wetColor), null, new Point(point.X, point.Y),
                        drawingAttributes.Width * s / 2, drawingAttributes.Height * s / 2);
                }
            }
        }

        /// <summary>
        /// 追加式重绘：每帧只把「新增的点段」画进一个新的 DrawingVisual，旧视觉完全不动。
        /// 以前是每帧重开同一个活跃 Visual 并重画最近一段点，WPF 会把旧内容包围盒与新内容
        /// 包围盒一起标脏，快速书写时这段区间很长，多指拉开时还会并成接近整屏。
        /// 追加式只标脏新增段，与希沃 DynamicRenderer 的做法一致。
        /// </summary>
        public void Redraw(bool forceRedraw = false)
        {
            RealtimeInkFrameScheduler.RecordInkTick();

            if (Stroke == null || _visualCanvas == null) return;

            var currentPointCount = Stroke.StylusPoints.Count;
            if (currentPointCount == 0) return;

            if (IsLaserStroke)
            {
                if (!_suppressedVisualCleared)
                {
                    InkLiveRender.ClearStroke(this);
                    _visualCanvas.Clear();
                    _predictionVisual = null;
                    _suppressedVisualCleared = true;
                }
                _predictionDirty = false;
                _lastRenderedPointCount = currentPointCount;
                _lastCommittedPointCount = currentPointCount;
                Redrawn?.Invoke(this);
                return;
            }
            if (!_suppressVisualRendering && _suppressedVisualCleared)
            {
                _suppressedVisualCleared = false;
                RebuildAll();
                return;
            }
            if (_suppressVisualRendering)
            {
                if (!_suppressedVisualCleared)
                {
                    InkLiveRender.ClearStroke(this);
                    _visualCanvas.Clear();
                    _predictionVisual = null;
                    _predictionPoints.Clear();
                    _predictionDirty = false;
                    _suppressedVisualCleared = true;
                }
                _lastRenderedPointCount = currentPointCount;
                _lastCommittedPointCount = currentPointCount;
                Redrawn?.Invoke(this);
                return;
            }

            if (forceRedraw || currentPointCount < _lastRenderedPointCount)
            {
                RebuildAll();
                return;
            }

            if (currentPointCount == _lastRenderedPointCount)
            {
                if (_predictionDirty) RenderPredictionVisual();
                return;
            }

            var startedAt = RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled ? Stopwatch.GetTimestamp() : 0L;
            var gen0CollectionCountStart = startedAt != 0L ? GC.CollectionCount(0) : -1;
            var gen1CollectionCountStart = startedAt != 0L ? GC.CollectionCount(1) : -1;
            var gen2CollectionCountStart = startedAt != 0L ? GC.CollectionCount(2) : -1;
            try
            {
                // 与上一段的最后一个点连起来，避免相邻视觉之间出现断点。
                var startIndex = _lastRenderedPointCount <= 0 ? 0 : _lastRenderedPointCount - 1;
                if (!TryRenderToInkThread(startIndex, currentPointCount, false))
                {
                    var visual = CreateDrawingVisual();
                    DrawSegment(visual, startIndex, currentPointCount);
                    _visualCanvas.AddVisual(visual);
                }

                _lastRenderedPointCount = currentPointCount;
                _lastCommittedPointCount = currentPointCount;
                if (_predictionDirty) RenderPredictionVisual();
                Redrawn?.Invoke(this);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            finally
            {
                if (startedAt != 0L)
                {
                    RealtimeInkPerformanceMonitor.RecordRedraw(
                        this,
                        Stopwatch.GetTimestamp() - startedAt,
                        false,
                        forceRedraw,
                        gen0CollectionCountStart,
                        gen1CollectionCountStart,
                        gen2CollectionCountStart);
                }
            }
        }

        /// <summary>整笔重建：清空全部视觉，把当前点集一次性画成一个 DrawingVisual。</summary>
        private void RebuildAll()
        {
            if (Stroke == null || _visualCanvas == null) return;

            _visualCanvas.Clear();
            _predictionVisual = null;
            _lastRenderedPointCount = -1;
            _lastCommittedPointCount = 0;

            var count = Stroke.StylusPoints.Count;
            if (count == 0)
            {
                InkLiveRender.ClearStroke(this);
                return;
            }
            if (_suppressVisualRendering || IsLaserStroke)
            {
                InkLiveRender.ClearStroke(this);
                _predictionVisual = null;
                _predictionPoints.Clear();
                _predictionDirty = false;
                _suppressedVisualCleared = true;
                _lastRenderedPointCount = count;
                _lastCommittedPointCount = count;
                Redrawn?.Invoke(this);
                return;
            }

            if (InkLiveRender.Enabled && InkLiveRender.IsReady)
            {
                if (!TryRenderToInkThread(0, count, true))
                {
                    InkLiveRender.ClearStroke(this);
                    var fallbackVisual = CreateDrawingVisual();
                    DrawSegment(fallbackVisual, 0, count);
                    _visualCanvas.AddVisual(fallbackVisual);
                }
            }
            else
            {
                InkLiveRender.ClearStroke(this);
                var visual = CreateDrawingVisual();
                DrawSegment(visual, 0, count);
                _visualCanvas.AddVisual(visual);
            }

            _lastRenderedPointCount = count;
            _lastCommittedPointCount = count;
            _suppressedVisualCleared = false;
            if (_predictionPoints.Count > 0)
            {
                _predictionDirty = true;
                RenderPredictionVisual();
            }
            Redrawn?.Invoke(this);
        }

        public void SetPredictionPoints(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count < 2)
            {
                if (_predictionPoints.Count == 0) return;
                _predictionPoints.Clear();
                _predictionDirty = true;
                return;
            }

            _predictionPoints.Clear();
            for (int i = 0; i < points.Count; i++)
                _predictionPoints.Add(points[i]);
            _predictionDirty = true;
        }

        public void ClearPrediction()
        {
            if (_predictionPoints.Count == 0 && _predictionVisual == null && !_predictionDirty)
                return;

            _predictionPoints.Clear();
            _predictionDirty = false;
            if (_predictionVisual != null)
            {
                using (_predictionVisual.RenderOpen())
                {
                }
            }
            if (InkLiveRender.Enabled && InkLiveRender.IsReady)
                InkLiveRender.ClearPrediction(this);
        }

        private void RenderPredictionVisual()
        {
            _predictionDirty = false;
            if (Stroke == null || _visualCanvas == null || IsLaserStroke) return;

            var drawingAttributes = Stroke.DrawingAttributes;
            var wetColor = ResolveWetInkRenderColor(drawingAttributes);
            if (InkLiveRender.Enabled && InkLiveRender.IsReady)
            {
                if (_predictionPoints.Count < 2)
                {
                    InkLiveRender.ClearPrediction(this);
                    return;
                }

                var ignorePressure = drawingAttributes.IgnorePressure;
                var endScale = Stroke.StylusPoints.Count > 0
                    ? PressureToVisualScale(Stroke.StylusPoints[Stroke.StylusPoints.Count - 1].PressureFactor, ignorePressure)
                    : 1.0;
                double thickness = Math.Max(0.35, drawingAttributes.Width * endScale);
                var segments = new InkLiveSegment[_predictionPoints.Count - 1];
                for (int i = 0; i < _predictionPoints.Count - 1; i++)
                {
                    segments[i] = new InkLiveSegment
                    {
                        X1 = (float)_predictionPoints[i].X,
                        Y1 = (float)_predictionPoints[i].Y,
                        X2 = (float)_predictionPoints[i + 1].X,
                        Y2 = (float)_predictionPoints[i + 1].Y,
                        Thickness = thickness,
                        IsDot = false
                    };
                }
                InkLiveRender.SubmitPrediction(this, segments, ToOpaqueRgb(wetColor));
                return;
            }

            if (_predictionVisual == null)
            {
                _predictionVisual = CreateDrawingVisual();
                _visualCanvas.AddVisual(_predictionVisual);
            }

            using (var dc = _predictionVisual.RenderOpen())
            {
                if (_predictionPoints.Count < 2) return;
                var ignorePressure = drawingAttributes.IgnorePressure;
                var endScale = Stroke.StylusPoints.Count > 0
                    ? PressureToVisualScale(Stroke.StylusPoints[Stroke.StylusPoints.Count - 1].PressureFactor, ignorePressure)
                    : 1.0;
                double thickness = Math.Max(0.35, drawingAttributes.Width * endScale);
                var pen = GetPen(wetColor, thickness);
                for (int i = 0; i < _predictionPoints.Count - 1; i++)
                    dc.DrawLine(pen, _predictionPoints[i], _predictionPoints[i + 1]);
            }
        }

        /// <summary>强制重绘。当点数回退（如停顿拉直替换 StylusPoints）时整笔重建。</summary>
        public void ForceRedraw()
        {
            if (Stroke == null || _visualCanvas == null) return;

            RealtimeInkFrameScheduler.RecordInkTick();
            RealtimeInkPerformanceMonitor.RecordForceRedraw(this);
            RebuildAll();
        }

        private readonly DrawingAttributes _drawingAttributes;

        private static Color ToOpaqueRgb(Color color)
            => Color.FromArgb(255, color.R, color.G, color.B);
    }
}
