using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 墨迹渐隐管理器 - 管理墨迹的渐隐动画和状态
    /// </summary>
    public class InkFadeManager
    {
        /// <summary>
        /// 激光笔迹标记 GUID（原由新墨迹系统 WpfStrokeCommitter 写入，撤回后本地持有以保证激光渐隐生效）。
        /// </summary>
        internal static readonly Guid LaserRenderModeGuid = new Guid("A69B0C9D-9A3A-4F91-8BE3-8E2DBB9AD4F7");

        #region Properties
        /// <summary>
        /// 是否启用墨迹渐隐功能
        /// </summary>
        public bool IsEnabled { get; set; }

        /// <summary>
        /// 墨迹渐隐时间（毫秒）
        /// </summary>
        public int FadeTime { get; set; } = 3000;

        public double FadeSpeedMultiplier { get; set; } = 1.0;

        public int AnimationDuration { get; set; } = 2000;
        #endregion

        #region Private Fields
        private readonly MainWindow _mainWindow;
        private readonly Dispatcher _dispatcher;
        private sealed class SegmentedAnimationState
        {
            public FrameworkElement Container;
            public readonly List<(DispatcherTimer Timer, EventHandler Handler)> Timers = new List<(DispatcherTimer, EventHandler)>();
            public DispatcherTimer SafetyTimer;
            public EventHandler SafetyHandler;
            public bool CleanedUp;
        }

        private sealed class LaserVisualBundle
        {
            public System.Windows.Controls.Canvas Container;
            public Path GlowPath;
            public Path BodyPath;
            public Path CorePath;
            public long StartTimestampTicks;
            public double Width;
            public Color Color;
        }

        private sealed class LaserProgressiveAnimationState
        {
            public Stroke Stroke;
            public UIElement Visual;
            public LaserVisualBundle Bundle;
            public Point[] Points;
            public double[] CumulativeLengths;
            public double TotalLength;
            public double InitialOpacity;
            public long StartTicks;
            public double DurationMs;
            public EventHandler RenderingHandler;
            public bool CleanedUp;
        }

        private readonly Dictionary<Stroke, DispatcherTimer> _fadeTimers;
        private readonly Dictionary<Stroke, EventHandler> _fadeTimerHandlers;
        private readonly Dictionary<Stroke, SegmentedAnimationState> _segmentedAnimations;
        private readonly Dictionary<Stroke, UIElement> _strokeVisuals;
        private readonly Dictionary<Stroke, Point> _strokeStartPoints;
        private readonly Dictionary<Stroke, Point> _strokeEndPoints;
        private readonly Dictionary<Stroke, int> _strokeAnimationDurations;
        private readonly Dictionary<Stroke, long> _strokeRawDurations;
        private readonly Dictionary<Stroke, LaserVisualBundle> _liveLaserVisuals;
        private readonly Dictionary<Stroke, LaserVisualBundle> _laserVisualBundles;
        private readonly Dictionary<Stroke, LaserProgressiveAnimationState> _laserProgressiveAnimations;
        #endregion

        #region Constructor
        public InkFadeManager(MainWindow mainWindow)
        {
            _mainWindow = mainWindow ?? throw new ArgumentNullException(nameof(mainWindow));
            _dispatcher = _mainWindow.Dispatcher;
            _fadeTimers = new Dictionary<Stroke, DispatcherTimer>();
            _fadeTimerHandlers = new Dictionary<Stroke, EventHandler>();
            _segmentedAnimations = new Dictionary<Stroke, SegmentedAnimationState>();
            _strokeVisuals = new Dictionary<Stroke, UIElement>();
            _strokeStartPoints = new Dictionary<Stroke, Point>();
            _strokeEndPoints = new Dictionary<Stroke, Point>();
            _strokeAnimationDurations = new Dictionary<Stroke, int>();
            _strokeRawDurations = new Dictionary<Stroke, long>();
            _liveLaserVisuals = new Dictionary<Stroke, LaserVisualBundle>();
            _laserVisualBundles = new Dictionary<Stroke, LaserVisualBundle>();
            _laserProgressiveAnimations = new Dictionary<Stroke, LaserProgressiveAnimationState>();
        }
        #endregion

        #region Public Methods
        internal int LiveLaserStrokeCount => _liveLaserVisuals.Count;
        internal int ActiveLaserProgressiveAnimationCount => _laserProgressiveAnimations.Count;
        internal bool HasLiveLaserStroke(Stroke stroke) => stroke != null && _liveLaserVisuals.ContainsKey(stroke);

        internal static int ComputeLaserFadeDurationMs(long strokeDurationMs, double fadeSpeedMultiplier, int defaultAnimationDuration)
        {
            double speed = fadeSpeedMultiplier > 0 && !double.IsNaN(fadeSpeedMultiplier) && !double.IsInfinity(fadeSpeedMultiplier)
                ? fadeSpeedMultiplier
                : 1.0;
            double fallbackBase = Math.Max(1000.0, defaultAnimationDuration);
            double baseDurationMs = strokeDurationMs > 0
                ? Math.Max(1000.0, strokeDurationMs)
                : fallbackBase;
            return Math.Max(120, (int)Math.Round(baseDurationMs / speed));
        }

        internal static double[] ComputeCumulativeArcLengths(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count == 0)
                return Array.Empty<double>();

            var lengths = new double[points.Count];
            double total = 0.0;
            lengths[0] = 0.0;
            for (int i = 1; i < points.Count; i++)
            {
                double dx = points[i].X - points[i - 1].X;
                double dy = points[i].Y - points[i - 1].Y;
                total += Math.Sqrt(dx * dx + dy * dy);
                lengths[i] = total;
            }
            return lengths;
        }

        internal static Point[] BuildTrimmedPolylineFromDistance(
            IReadOnlyList<Point> points,
            double[] cumulativeLengths,
            double startDistance)
        {
            if (points == null || points.Count == 0 || cumulativeLengths == null || cumulativeLengths.Length != points.Count)
                return Array.Empty<Point>();

            double totalLength = cumulativeLengths[cumulativeLengths.Length - 1];
            if (points.Count == 1 || totalLength <= 1e-6)
                return new[] { points[points.Count - 1] };

            if (startDistance <= 0.0)
            {
                var full = new Point[points.Count];
                for (int i = 0; i < points.Count; i++) full[i] = points[i];
                return full;
            }

            if (startDistance >= totalLength)
                return Array.Empty<Point>();

            int segEnd = Array.BinarySearch(cumulativeLengths, startDistance);
            if (segEnd < 0)
                segEnd = ~segEnd;
            else
                segEnd = Math.Min(points.Count - 1, segEnd + 1);

            if (segEnd <= 0) segEnd = 1;
            if (segEnd >= points.Count)
                return Array.Empty<Point>();

            int segStart = segEnd - 1;
            double segStartDist = cumulativeLengths[segStart];
            double segEndDist = cumulativeLengths[segEnd];
            double segLen = segEndDist - segStartDist;
            double t = segLen > 1e-9 ? Math.Clamp((startDistance - segStartDist) / segLen, 0.0, 1.0) : 0.0;

            var p0 = points[segStart];
            var p1 = points[segEnd];
            var trimmedHead = new Point(
                p0.X + (p1.X - p0.X) * t,
                p0.Y + (p1.Y - p0.Y) * t);

            int remainingCount = points.Count - segEnd;
            var result = new Point[remainingCount + 1];
            result[0] = trimmedHead;
            for (int i = 0; i < remainingCount; i++)
                result[i + 1] = points[segEnd + i];
            return result;
        }

        internal static StreamGeometry BuildLaserStreamGeometry(IReadOnlyList<Point> points)
        {
            if (points == null || points.Count == 0)
                return null;

            var geometry = new StreamGeometry();
            using (var ctx = geometry.Open())
            {
                ctx.BeginFigure(points[0], isFilled: false, isClosed: false);
                if (points.Count == 1)
                {
                    ctx.LineTo(new Point(points[0].X + 0.01, points[0].Y), isStroked: true, isSmoothJoin: true);
                }
                else
                {
                    var rest = new List<Point>(points.Count - 1);
                    for (int i = 1; i < points.Count; i++)
                        rest.Add(points[i]);
                    ctx.PolyLineTo(rest, isStroked: true, isSmoothJoin: true);
                }
            }
            if (geometry.CanFreeze)
                geometry.Freeze();
            return geometry;
        }

        /// <summary>
        /// 实时更新正在绘制的激光笔霓虹视觉，使落笔拖动过程即时呈现 3 层外发光 + 白芯激光效果。
        /// 支持附加曲率预测尾段（仅用于实时视觉，不写入提交笔画）。
        /// </summary>
        internal void UpdateLiveLaserStroke(Stroke stroke, IReadOnlyList<Point> predictionPoints = null)
        {
            if (!IsEnabled || stroke?.StylusPoints == null || stroke.StylusPoints.Count == 0)
                return;

            Point[] predictionSnapshot = null;
            if (predictionPoints != null && predictionPoints.Count > 0)
            {
                predictionSnapshot = new Point[predictionPoints.Count];
                for (int i = 0; i < predictionPoints.Count; i++)
                    predictionSnapshot[i] = predictionPoints[i];
            }

            void Apply()
            {
                try
                {
                    if (!stroke.ContainsPropertyData(LaserRenderModeGuid))
                        stroke.AddPropertyData(LaserRenderModeGuid, true);

                    var points = ExtractPointsWithPrediction(stroke.StylusPoints, predictionSnapshot);
                    var geometry = BuildLaserStreamGeometry(points);
                    if (geometry == null)
                        return;

                    if (!_liveLaserVisuals.TryGetValue(stroke, out var bundle))
                    {
                        bundle = CreateLaserVisualBundle(geometry, stroke.DrawingAttributes);
                        if (bundle == null)
                            return;
                        bundle.StartTimestampTicks = Stopwatch.GetTimestamp();
                        _liveLaserVisuals[stroke] = bundle;
                        AttachVisualToHostPanel(bundle.Container);
                    }
                    else
                    {
                        UpdateLaserBundleAppearanceIfNeeded(bundle, stroke.DrawingAttributes);
                        ApplyLaserBundleGeometry(bundle, geometry);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"更新实时激光笔视觉失败: {ex}", LogHelper.LogType.Error);
                }
            }

            if (_dispatcher.CheckAccess()) Apply();
            else _dispatcher.InvokeAsync(Apply);
        }

        private static Point[] ExtractPointsWithPrediction(StylusPointCollection stylusPoints, Point[] predictionPoints)
        {
            if (predictionPoints == null || predictionPoints.Length == 0)
                return ExtractPoints(stylusPoints);

            int baseCount = stylusPoints?.Count ?? 0;
            if (baseCount == 0)
                return Array.Empty<Point>();

            Point lastBase = stylusPoints[baseCount - 1].ToPoint();
            int startPred = 0;
            while (startPred < predictionPoints.Length)
            {
                var p = predictionPoints[startPred];
                if (Math.Abs(p.X - lastBase.X) <= 0.05 && Math.Abs(p.Y - lastBase.Y) <= 0.05)
                    startPred++;
                else
                    break;
            }

            int extraCount = predictionPoints.Length - startPred;
            if (extraCount <= 0)
                return ExtractPoints(stylusPoints);

            var pts = new Point[baseCount + extraCount];
            for (int i = 0; i < baseCount; i++)
                pts[i] = stylusPoints[i].ToPoint();
            for (int i = 0; i < extraCount; i++)
                pts[baseCount + i] = predictionPoints[startPred + i];
            return pts;
        }

        /// <summary>
        /// 取消尚未提交的实时激光笔视觉（如双指手势打断、窗口失活、触点被取消）。
        /// </summary>
        internal void CancelLiveLaserStroke(Stroke stroke)
        {
            if (stroke == null) return;
            if (!_liveLaserVisuals.TryGetValue(stroke, out var bundle))
                return;
            _liveLaserVisuals.Remove(stroke);
            RemoveVisualFromHostPanel(bundle.Container);
        }

        /// <summary>
        /// 添加需要渐隐的墨迹
        /// </summary>
        /// <param name="stroke">墨迹对象</param>
        /// <param name="startPoint">落笔点</param>
        /// <param name="endPoint">抬笔点</param>
        public void AddFadingStroke(Stroke stroke, Point startPoint, Point endPoint, long strokeDurationMs = 0)
        {
            if (!IsEnabled || stroke == null)
            {
                return;
            }

            try
            {
                if (!_mainWindow.ShouldKeepWpfEditingModeNoneForManualInk()
                    && _mainWindow.inkCanvas.EditingMode != InkCanvasEditingMode.Ink)
                {
                    _mainWindow.inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                }

                bool isLaser = IsLaserStroke(stroke);
                UIElement strokeVisual;
                bool alreadyAttached = false;
                long effectiveStrokeDurationMs = strokeDurationMs;

                if (isLaser)
                {
                    var points = ExtractPoints(stroke.StylusPoints);
                    var geometry = BuildLaserStreamGeometry(points);
                    if (geometry == null)
                        return;

                    if (_liveLaserVisuals.TryGetValue(stroke, out var liveBundle))
                    {
                        _liveLaserVisuals.Remove(stroke);
                        if (effectiveStrokeDurationMs <= 0 && liveBundle.StartTimestampTicks > 0)
                        {
                            effectiveStrokeDurationMs = Math.Max(
                                1L,
                                (long)Math.Round((Stopwatch.GetTimestamp() - liveBundle.StartTimestampTicks) * 1000.0 / Stopwatch.Frequency));
                        }
                        UpdateLaserBundleAppearanceIfNeeded(liveBundle, stroke.DrawingAttributes);
                        ApplyLaserBundleGeometry(liveBundle, geometry);
                        _laserVisualBundles[stroke] = liveBundle;
                        strokeVisual = liveBundle.Container;
                        alreadyAttached = true;
                    }
                    else
                    {
                        var bundle = CreateLaserVisualBundle(geometry, stroke.DrawingAttributes);
                        if (bundle == null)
                            return;
                        _laserVisualBundles[stroke] = bundle;
                        strokeVisual = bundle.Container;
                    }
                }
                else
                {
                    strokeVisual = CreateStrokeVisual(stroke);
                    if (strokeVisual == null) return;
                }

                _strokeStartPoints[stroke] = startPoint;
                _strokeEndPoints[stroke] = endPoint;
                _strokeRawDurations[stroke] = effectiveStrokeDurationMs;

                int animationDuration;
                if (isLaser)
                {
                    animationDuration = ComputeLaserFadeDurationMs(effectiveStrokeDurationMs, FadeSpeedMultiplier, AnimationDuration);
                }
                else if (effectiveStrokeDurationMs > 0)
                {
                    if (FadeSpeedMultiplier <= 0) FadeSpeedMultiplier = 1.0;
                    animationDuration = Math.Max(20, (int)(effectiveStrokeDurationMs / FadeSpeedMultiplier));
                }
                else
                {
                    animationDuration = GetEffectiveAnimationDuration();
                }

                _strokeAnimationDurations[stroke] = animationDuration;

                StopAndRemoveFadeTimer(stroke);
                CancelSegmentedAnimation(stroke);
                CancelLaserProgressiveAnimation(stroke);

                _strokeVisuals[stroke] = strokeVisual;

                var timer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(Math.Max(0, FadeTime))
                };

                EventHandler tickHandler = null;
                tickHandler = (sender, e) =>
                {
                    timer.Tick -= tickHandler;  // 解除订阅，打破 timer → lambda → timer 循环引用
                    _fadeTimerHandlers.Remove(stroke);
                    _fadeTimers.Remove(stroke);
                    timer.Stop();
                    StartFadeAnimation(stroke);
                };
                timer.Tick += tickHandler;

                _fadeTimers[stroke] = timer;
                _fadeTimerHandlers[stroke] = tickHandler;
                timer.Start();

                if (!alreadyAttached)
                {
                    if (_dispatcher.CheckAccess())
                    {
                        AttachVisualToHostPanel(strokeVisual);
                    }
                    else
                    {
                        _dispatcher.InvokeAsync(() => AttachVisualToHostPanel(strokeVisual));
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"添加渐隐墨迹失败: {ex}", LogHelper.LogType.Error);
            }
        }

        private void AttachVisualToHostPanel(UIElement visual)
        {
            if (visual == null) return;
            try
            {
                var hostPanel = _mainWindow.GetFadeOverlayHostPanel(out var origin);
                if (hostPanel == null)
                {
                    if (_mainWindow.inkCanvas != null && !_mainWindow.inkCanvas.Children.Contains(visual))
                        _mainWindow.inkCanvas.Children.Add(visual);
                    return;
                }

                if (hostPanel is System.Windows.Controls.Canvas)
                {
                    System.Windows.Controls.Canvas.SetLeft(visual, Math.Abs(origin.X) > 1e-3 ? origin.X : 0.0);
                    System.Windows.Controls.Canvas.SetTop(visual, Math.Abs(origin.Y) > 1e-3 ? origin.Y : 0.0);
                }

                var currentParent = (visual as FrameworkElement)?.Parent as Panel
                    ?? VisualTreeHelper.GetParent(visual) as Panel;
                if (currentParent != null && !ReferenceEquals(currentParent, hostPanel))
                {
                    currentParent.Children.Remove(visual);
                }
                else if (_mainWindow.inkCanvas != null && _mainWindow.inkCanvas.Children.Contains(visual))
                {
                    _mainWindow.inkCanvas.Children.Remove(visual);
                }

                if (!hostPanel.Children.Contains(visual))
                {
                    hostPanel.Children.Add(visual);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"添加墨迹视觉元素到画布失败: {ex}", LogHelper.LogType.Error);
            }
        }

        private void RemoveVisualFromHostPanel(UIElement visual)
        {
            if (visual == null) return;
            void RemoveCore()
            {
                try
                {
                    var actualParent = (visual as FrameworkElement)?.Parent as Panel
                        ?? VisualTreeHelper.GetParent(visual) as Panel;
                    if (actualParent != null && actualParent.Children.Contains(visual))
                    {
                        actualParent.Children.Remove(visual);
                        return;
                    }

                    var laserLayer = _mainWindow.ScreenChromeWindowInstance?.LaserOverlayHost;
                    if (laserLayer != null && laserLayer.Children.Contains(visual))
                    {
                        laserLayer.Children.Remove(visual);
                        return;
                    }

                    var parent = _mainWindow.inkCanvas?.Parent as Panel;
                    if (parent != null && parent.Children.Contains(visual))
                    {
                        parent.Children.Remove(visual);
                    }
                    else if (_mainWindow.inkCanvas != null && _mainWindow.inkCanvas.Children.Contains(visual))
                    {
                        _mainWindow.inkCanvas.Children.Remove(visual);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"从画布移除墨迹视觉元素失败: {ex}", LogHelper.LogType.Error);
                }
            }

            if (_dispatcher.CheckAccess()) RemoveCore();
            else _dispatcher.InvokeAsync(RemoveCore);
        }

        private void StopAndRemoveFadeTimer(Stroke stroke)
        {
            if (_fadeTimers.TryGetValue(stroke, out var timer))
            {
                timer.Stop();
                if (_fadeTimerHandlers.TryGetValue(stroke, out var handler))
                {
                    timer.Tick -= handler;
                    _fadeTimerHandlers.Remove(stroke);
                }
                _fadeTimers.Remove(stroke);
            }
        }

        private void CancelSegmentedAnimation(Stroke stroke)
        {
            if (!_segmentedAnimations.TryGetValue(stroke, out var state)) return;
            _segmentedAnimations.Remove(stroke);
            CleanupSegmentedState(state);
        }

        private void CancelLaserProgressiveAnimation(Stroke stroke)
        {
            if (stroke == null || !_laserProgressiveAnimations.TryGetValue(stroke, out var state))
                return;
            _laserProgressiveAnimations.Remove(stroke);
            CleanupLaserProgressiveState(state);
        }

        private static void CleanupLaserProgressiveState(LaserProgressiveAnimationState state)
        {
            if (state == null || state.CleanedUp) return;
            state.CleanedUp = true;
            if (state.RenderingHandler != null)
            {
                CompositionTarget.Rendering -= state.RenderingHandler;
                state.RenderingHandler = null;
            }
        }

        private void CleanupSegmentedState(SegmentedAnimationState state)
        {
            if (state == null || state.CleanedUp) return;
            state.CleanedUp = true;

            foreach (var (t, h) in state.Timers)
            {
                t.Stop();
                if (h != null) t.Tick -= h;
            }
            state.Timers.Clear();

            if (state.SafetyTimer != null)
            {
                state.SafetyTimer.Stop();
                if (state.SafetyHandler != null) state.SafetyTimer.Tick -= state.SafetyHandler;
                state.SafetyTimer = null;
                state.SafetyHandler = null;
            }

            if (state.Container != null)
            {
                var container = state.Container;
                state.Container = null;
                RemoveVisualFromHostPanel(container);
            }
        }

        /// <summary>
        /// 移除墨迹
        /// </summary>
        /// <param name="stroke">要移除的墨迹</param>
        public void RemoveStroke(Stroke stroke)
        {
            if (stroke == null) return;

            try
            {
                StopAndRemoveFadeTimer(stroke);
                CancelSegmentedAnimation(stroke);
                CancelLaserProgressiveAnimation(stroke);
                CancelLiveLaserStroke(stroke);

                if (_strokeVisuals.TryGetValue(stroke, out var visual))
                {
                    RemoveVisualFromHostPanel(visual);
                    _strokeVisuals.Remove(stroke);
                }

                _laserVisualBundles.Remove(stroke);
                _strokeStartPoints.Remove(stroke);
                _strokeEndPoints.Remove(stroke);
                _strokeAnimationDurations.Remove(stroke);
                _strokeRawDurations.Remove(stroke);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"移除渐隐墨迹失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 清除所有渐隐墨迹
        /// </summary>
        public void ClearAllFadingStrokes()
        {
            try
            {
                foreach (var kvp in _fadeTimers)
                {
                    kvp.Value.Stop();
                    if (_fadeTimerHandlers.TryGetValue(kvp.Key, out var handler))
                    {
                        kvp.Value.Tick -= handler;
                    }
                }

                _fadeTimers.Clear();
                _fadeTimerHandlers.Clear();

                var segmentedSnapshot = new List<SegmentedAnimationState>(_segmentedAnimations.Values);
                _segmentedAnimations.Clear();
                foreach (var state in segmentedSnapshot)
                {
                    CleanupSegmentedState(state);
                }

                var laserProgSnapshot = new List<LaserProgressiveAnimationState>(_laserProgressiveAnimations.Values);
                _laserProgressiveAnimations.Clear();
                foreach (var state in laserProgSnapshot)
                {
                    CleanupLaserProgressiveState(state);
                }

                var visualsSnapshot = new List<UIElement>(_strokeVisuals.Values);
                foreach (var live in _liveLaserVisuals.Values)
                {
                    if (live?.Container != null)
                        visualsSnapshot.Add(live.Container);
                }
                _liveLaserVisuals.Clear();
                _laserVisualBundles.Clear();
                _strokeVisuals.Clear();
                _strokeStartPoints.Clear();
                _strokeEndPoints.Clear();
                _strokeAnimationDurations.Clear();
                _strokeRawDurations.Clear();

                foreach (var visual in visualsSnapshot)
                {
                    RemoveVisualFromHostPanel(visual);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"清除所有渐隐墨迹失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 更新渐隐时间设置
        /// </summary>
        /// <param name="fadeTime">新的渐隐时间（毫秒）</param>
        public void UpdateFadeTime(int fadeTime)
        {
            FadeTime = fadeTime;

            foreach (var kvp in _fadeTimers)
            {
                var stroke = kvp.Key;
                var timer = kvp.Value;

                timer.Stop();
                timer.Interval = TimeSpan.FromMilliseconds(Math.Max(0, FadeTime));
                timer.Start();
            }
        }

        public void UpdateFadeSpeedMultiplier(double multiplier)
        {
            FadeSpeedMultiplier = multiplier;
            foreach (var stroke in new List<Stroke>(_fadeTimers.Keys))
            {
                if (!IsLaserStroke(stroke)) continue;
                _strokeRawDurations.TryGetValue(stroke, out var rawDurationMs);
                _strokeAnimationDurations[stroke] = ComputeLaserFadeDurationMs(rawDurationMs, FadeSpeedMultiplier, AnimationDuration);
            }
        }

        private int GetEffectiveAnimationDuration()
        {
            if (FadeSpeedMultiplier <= 0) FadeSpeedMultiplier = 1.0;
            return Math.Max(20, (int)(AnimationDuration / FadeSpeedMultiplier));
        }

        private int GetStrokeAnimationDuration(Stroke stroke)
        {
            if (_strokeAnimationDurations.TryGetValue(stroke, out var animDuration) && animDuration > 0)
            {
                return Math.Max(20, animDuration);
            }
            return GetEffectiveAnimationDuration();
        }



        /// <summary>
        /// 启用墨迹渐隐功能
        /// </summary>
        public void Enable()
        {
            LogHelper.WriteLogToFile("[Ink] 墨迹渐隐已启用", LogHelper.LogType.Info);
            IsEnabled = true;
        }

        /// <summary>
        /// 禁用墨迹渐隐功能
        /// </summary>
        public void Disable()
        {
            LogHelper.WriteLogToFile("[Ink] 墨迹渐隐已禁用", LogHelper.LogType.Info);
            IsEnabled = false;
        }
        #endregion

        #region Private Methods
        /// <summary>
        /// 创建墨迹的视觉元素
        /// </summary>
        /// <param name="stroke">墨迹对象</param>
        /// <returns>视觉元素</returns>
        private UIElement CreateStrokeVisual(Stroke stroke)
        {
            try
            {
                var geometry = stroke.GetGeometry();
                if (geometry == null)
                {
                    return null;
                }

                var drawingAttribs = stroke.DrawingAttributes;
                if (IsLaserStroke(stroke))
                {
                    return CreateLaserStrokeVisual(stroke);
                }

                var path = new Path
                {
                    Data = geometry,
                    Stroke = new SolidColorBrush(drawingAttribs.Color),
                    StrokeThickness = drawingAttribs.Width,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round,
                    StrokeLineJoin = PenLineJoin.Round,
                    Fill = drawingAttribs.IsHighlighter ? new SolidColorBrush(drawingAttribs.Color) : null,
                    Opacity = 0.95,
                    UseLayoutRounding = false,
                    SnapsToDevicePixels = false
                };

                if (drawingAttribs.IsHighlighter)
                {
                    path.Opacity = 0.4;
                    path.StrokeStartLineCap = PenLineCap.Flat;
                    path.StrokeEndLineCap = PenLineCap.Flat;
                    path.StrokeLineJoin = PenLineJoin.Miter;

                    if (drawingAttribs.Width < 20)
                    {
                        path.StrokeThickness = Math.Max(drawingAttribs.Width * 1.5, 20);
                    }

                    path.Effect = new BlurEffect
                    {
                        Radius = 0.5,
                        KernelType = KernelType.Gaussian
                    };
                }

                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private bool IsLaserStroke(Stroke stroke)
        {
            return stroke != null
                && stroke.ContainsPropertyData(LaserRenderModeGuid);
        }

        private static Point[] ExtractPoints(StylusPointCollection stylusPoints)
        {
            if (stylusPoints == null || stylusPoints.Count == 0)
                return Array.Empty<Point>();

            var pts = new Point[stylusPoints.Count];
            for (int i = 0; i < stylusPoints.Count; i++)
                pts[i] = stylusPoints[i].ToPoint();
            return pts;
        }

        private UIElement CreateLaserStrokeVisual(Stroke stroke)
        {
            if (stroke?.StylusPoints == null || stroke.StylusPoints.Count == 0)
                return null;

            var centerlineGeometry = BuildLaserStreamGeometry(ExtractPoints(stroke.StylusPoints));
            if (centerlineGeometry == null)
                return null;

            return CreateLaserVisualBundle(centerlineGeometry, stroke.DrawingAttributes)?.Container;
        }

        private LaserVisualBundle CreateLaserVisualBundle(Geometry centerlineGeometry, DrawingAttributes drawingAttribs)
        {
            if (centerlineGeometry == null || drawingAttribs == null)
                return null;

            var container = new System.Windows.Controls.Canvas
            {
                Opacity = 1.0,
                IsHitTestVisible = false,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false
            };
            Panel.SetZIndex(container, 902);

            var baseThickness = Math.Max(0.8, drawingAttribs.Width);
            var glowThickness = Math.Max(baseThickness * 2.2, baseThickness + 4);
            var bodyThickness = Math.Max(1.0, baseThickness * 1.02);
            var coreThickness = Math.Max(0.85, baseThickness * 0.38);
            var bodyColor = BlendTowardWhite(drawingAttribs.Color, 0.08);
            var coreColor = BlendTowardWhite(drawingAttribs.Color, 0.94);

            var glowPath = CreateLaserLayerPath(centerlineGeometry, glowThickness, drawingAttribs.Color, 0.22, blurRadius: Math.Max(6.0, glowThickness * 0.55));
            var bodyPath = CreateLaserLayerPath(centerlineGeometry, bodyThickness, bodyColor, 0.92, blurRadius: 0.0);
            var corePath = CreateLaserLayerPath(centerlineGeometry, coreThickness, coreColor, 0.98, blurRadius: Math.Max(0.3, coreThickness * 0.12));

            container.Children.Add(glowPath);
            container.Children.Add(bodyPath);
            container.Children.Add(corePath);

            return new LaserVisualBundle
            {
                Container = container,
                GlowPath = glowPath,
                BodyPath = bodyPath,
                CorePath = corePath,
                Width = drawingAttribs.Width,
                Color = drawingAttribs.Color
            };
        }

        private static void ApplyLaserBundleGeometry(LaserVisualBundle bundle, Geometry geometry)
        {
            if (bundle == null || geometry == null) return;
            bundle.GlowPath.Data = geometry;
            bundle.BodyPath.Data = geometry;
            bundle.CorePath.Data = geometry;
        }

        private void UpdateLaserBundleAppearanceIfNeeded(LaserVisualBundle bundle, DrawingAttributes drawingAttribs)
        {
            if (bundle == null || drawingAttribs == null) return;
            if (Math.Abs(bundle.Width - drawingAttribs.Width) < 1e-4 && bundle.Color == drawingAttribs.Color)
                return;

            bundle.Width = drawingAttribs.Width;
            bundle.Color = drawingAttribs.Color;

            var baseThickness = Math.Max(0.8, drawingAttribs.Width);
            var glowThickness = Math.Max(baseThickness * 2.2, baseThickness + 4);
            var bodyThickness = Math.Max(1.0, baseThickness * 1.02);
            var coreThickness = Math.Max(0.85, baseThickness * 0.38);
            var bodyColor = BlendTowardWhite(drawingAttribs.Color, 0.08);
            var coreColor = BlendTowardWhite(drawingAttribs.Color, 0.94);

            bundle.GlowPath.StrokeThickness = glowThickness;
            bundle.GlowPath.Stroke = CreateFrozenOpaqueBrush(drawingAttribs.Color);
            bundle.GlowPath.Effect = new BlurEffect
            {
                Radius = Math.Max(6.0, glowThickness * 0.55),
                KernelType = KernelType.Gaussian
            };

            bundle.BodyPath.StrokeThickness = bodyThickness;
            bundle.BodyPath.Stroke = CreateFrozenOpaqueBrush(bodyColor);

            bundle.CorePath.StrokeThickness = coreThickness;
            bundle.CorePath.Stroke = CreateFrozenOpaqueBrush(coreColor);
            bundle.CorePath.Effect = new BlurEffect
            {
                Radius = Math.Max(0.3, coreThickness * 0.12),
                KernelType = KernelType.Gaussian
            };
        }

        private static SolidColorBrush CreateFrozenOpaqueBrush(Color color)
        {
            var brush = new SolidColorBrush(Color.FromArgb(255, color.R, color.G, color.B));
            if (brush.CanFreeze) brush.Freeze();
            return brush;
        }

        private Path CreateLaserLayerPath(Geometry centerlineGeometry, double thickness, Color color, double opacity, double blurRadius)
        {
            var path = new Path
            {
                Data = centerlineGeometry.IsFrozen ? centerlineGeometry : centerlineGeometry.Clone(),
                Stroke = CreateFrozenOpaqueBrush(color),
                StrokeThickness = thickness,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = null,
                Opacity = opacity,
                UseLayoutRounding = false,
                SnapsToDevicePixels = false,
                IsHitTestVisible = false
            };

            if (blurRadius > 0.01)
            {
                path.Effect = new BlurEffect
                {
                    Radius = blurRadius,
                    KernelType = KernelType.Gaussian
                };
            }

            return path;
        }

        private static Color BlendTowardWhite(Color color, double amount)
        {
            amount = Math.Max(0.0, Math.Min(1.0, amount));
            return Color.FromArgb(
                color.A,
                (byte)Math.Round(color.R + ((255 - color.R) * amount)),
                (byte)Math.Round(color.G + ((255 - color.G) * amount)),
                (byte)Math.Round(color.B + ((255 - color.B) * amount)));
        }

        /// <summary>
        /// 开始渐隐动画
        /// </summary>
        /// <param name="stroke">要渐隐的墨迹</param>
        private void StartFadeAnimation(Stroke stroke)
        {
            if (!_strokeVisuals.TryGetValue(stroke, out var visual)) return;

            try
            {
                _dispatcher.InvokeAsync(() =>
                {
                    var currentOpacity = visual.Opacity;
                    var isHighlighter = stroke.DrawingAttributes.IsHighlighter;
                    var isLaser = IsLaserStroke(stroke);

                    int animDuration = GetStrokeAnimationDuration(stroke);

                    if (isLaser)
                    {
                        StartLaserProgressiveFadeAnimation(visual, stroke, currentOpacity, animDuration);
                    }
                    else if (isHighlighter)
                    {
                        StartUnifiedFadeAnimation(visual, stroke, currentOpacity, animDuration);
                    }
                    else
                    {
                        StartProgressiveFadeAnimation(visual, stroke, currentOpacity, animDuration);
                    }
                });
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"开始渐隐动画失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 激光笔连续弧长从头到尾平滑收回动画：逐帧沿路径长度裁切 3 层霓虹几何，
        /// 避免离散分段叠加产生的光晕接缝与卡顿，速度受激光笔菜单「渐隐速度倍率」控制。
        /// </summary>
        private void StartLaserProgressiveFadeAnimation(UIElement visual, Stroke stroke, double currentOpacity, int duration)
        {
            try
            {
                if (!_laserVisualBundles.TryGetValue(stroke, out var bundle) || bundle == null)
                {
                    StartUnifiedFadeAnimation(visual, stroke, currentOpacity, duration);
                    return;
                }

                var points = ExtractPoints(stroke.StylusPoints);
                var cumulativeLengths = ComputeCumulativeArcLengths(points);
                double totalLength = cumulativeLengths.Length > 0
                    ? cumulativeLengths[cumulativeLengths.Length - 1]
                    : 0.0;

                // 单点点击或极短点状笔迹无法沿路径从头到尾收回，使用平滑整体淡出。
                if (points.Length < 2 || totalLength < 1.0)
                {
                    StartUnifiedFadeAnimation(visual, stroke, currentOpacity, duration);
                    return;
                }

                CancelLaserProgressiveAnimation(stroke);

                var state = new LaserProgressiveAnimationState
                {
                    Stroke = stroke,
                    Visual = visual,
                    Bundle = bundle,
                    Points = points,
                    CumulativeLengths = cumulativeLengths,
                    TotalLength = totalLength,
                    InitialOpacity = currentOpacity,
                    StartTicks = Stopwatch.GetTimestamp(),
                    DurationMs = Math.Max(120.0, duration)
                };

                state.RenderingHandler = (s, e) =>
                {
                    if (state.CleanedUp) return;

                    double elapsedMs = (Stopwatch.GetTimestamp() - state.StartTicks) * 1000.0 / Stopwatch.Frequency;
                    double progress = Math.Clamp(elapsedMs / state.DurationMs, 0.0, 1.0);
                    if (progress >= 1.0)
                    {
                        CancelLaserProgressiveAnimation(stroke);
                        OnAnimationCompleted(state.Visual, state.Stroke);
                        return;
                    }

                    double headDistance = progress * state.TotalLength;
                    var trimmedPoints = BuildTrimmedPolylineFromDistance(state.Points, state.CumulativeLengths, headDistance);
                    if (trimmedPoints.Length == 0)
                    {
                        CancelLaserProgressiveAnimation(stroke);
                        OnAnimationCompleted(state.Visual, state.Stroke);
                        return;
                    }

                    var trimmedGeometry = BuildLaserStreamGeometry(trimmedPoints);
                    if (trimmedGeometry != null)
                        ApplyLaserBundleGeometry(state.Bundle, trimmedGeometry);

                    // 末尾最后 12% 柔和淡出，避免激光尾点突兀消失。
                    const double tailFadeStart = 0.88;
                    if (progress > tailFadeStart)
                    {
                        double tailProgress = Math.Clamp((progress - tailFadeStart) / (1.0 - tailFadeStart), 0.0, 1.0);
                        state.Bundle.Container.Opacity = state.InitialOpacity * (1.0 - tailProgress);
                    }
                };

                _laserProgressiveAnimations[stroke] = state;
                CompositionTarget.Rendering += state.RenderingHandler;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"激光笔从头到尾渐隐动画失败: {ex}", LogHelper.LogType.Error);
                StartUnifiedFadeAnimation(visual, stroke, currentOpacity, duration);
            }
        }

        private void StartUnifiedFadeAnimation(UIElement visual, Stroke stroke, double currentOpacity, int duration)
        {
            try
            {
                // 创建透明度动画，模拟擦除时的效果
                var fadeAnimation = new DoubleAnimation
                {
                    From = currentOpacity,
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(duration),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut }
                };

                // 如果是高亮笔或激光笔，添加轻微的缩放效果，使渐隐更加自然
                if (stroke.DrawingAttributes.IsHighlighter || IsLaserStroke(stroke))
                {
                    // 创建轻微的缩放动画，模拟墨迹"蒸发"的效果
                    var scaleAnimation = new DoubleAnimation
                    {
                        From = 1.0,
                        To = IsLaserStroke(stroke) ? 0.985 : 0.95,
                        Duration = TimeSpan.FromMilliseconds(duration),
                        EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                    };

                    // 创建缩放变换
                    var scaleTransform = new ScaleTransform();
                    visual.RenderTransform = scaleTransform;
                    visual.RenderTransformOrigin = new Point(0.5, 0.5);

                    // 应用缩放动画
                    scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnimation);
                    scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnimation);
                }

                // 添加动画完成事件（OnAnimationCompleted 内部会解除动画时钟）
                EventHandler completedHandler = null;
                completedHandler = (sender, e) =>
                {
                    fadeAnimation.Completed -= completedHandler;
                    OnAnimationCompleted(visual, stroke);
                };
                fadeAnimation.Completed += completedHandler;

                // 应用透明度动画
                visual.BeginAnimation(UIElement.OpacityProperty, fadeAnimation);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"统一渐隐动画失败: {ex}", LogHelper.LogType.Error);
                OnAnimationCompleted(visual, stroke);
            }
        }

        private void StartProgressiveFadeAnimation(UIElement visual, Stroke stroke, double currentOpacity, int duration)
        {
            try
            {
                // 确保所有墨迹都能显示动画，包括短墨迹
                if (stroke.StylusPoints.Count < 2)
                {
                    // 只有1个点的墨迹也使用分段动画，确保视觉效果
                    CreateSegmentedStroke(visual, stroke, currentOpacity, duration);
                    return;
                }

                // 将墨迹分段并创建多个 Path
                CreateSegmentedStroke(visual, stroke, currentOpacity, duration);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"渐进式渐隐动画失败: {ex}", LogHelper.LogType.Error);
                // 失败时回退到简单动画
                StartSimpleFadeAnimation(visual, stroke, currentOpacity, duration);
            }
        }

        /// <summary>
        /// 创建分段墨迹并开始渐进消失
        /// </summary>
        private void CreateSegmentedStroke(UIElement originalVisual, Stroke stroke, double opacity, int duration)
        {
            try
            {
                var stylusPoints = stroke.StylusPoints;
                var totalPoints = stylusPoints.Count;

                var strokeLength = CalculateStrokeLength(stylusPoints);
                var segmentCount = CalculateOptimalSegmentCount(totalPoints, strokeLength);

                segmentCount = Math.Max(segmentCount, 4);

                var pointsPerSegment = Math.Max(1, totalPoints / segmentCount);

                originalVisual.Visibility = Visibility.Hidden;

                var segmentContainer = new System.Windows.Controls.Canvas
                {
                    IsHitTestVisible = false
                };
                var originalAlpha = stroke.DrawingAttributes.Color.A;
                segmentContainer.Opacity = originalAlpha / 255.0 * opacity;

                var segments = new List<UIElement>();

                for (int i = 0; i < segmentCount; i++)
                {
                    var startIndex = i * pointsPerSegment;
                    var endIndex = (i == segmentCount - 1) ? totalPoints - 1 : (i + 1) * pointsPerSegment;

                    if (endIndex <= startIndex && totalPoints > 1)
                    {
                        startIndex = i;
                        endIndex = Math.Min(i + 1, totalPoints - 1);
                    }

                    var overlap = Math.Max(1, pointsPerSegment / 6);
                    var actualStartIndex = Math.Max(0, startIndex - overlap);
                    var actualEndIndex = Math.Min(totalPoints - 1, endIndex + overlap);

                    var segment = CreateStrokeSegment(stroke, actualStartIndex, actualEndIndex,
                        i == 0, i == segmentCount - 1);
                    if (segment != null)
                    {
                        segments.Add(segment);
                        segmentContainer.Children.Add(segment);
                    }
                }

                AttachVisualToHostPanel(segmentContainer);

                StartSegmentedFadeAnimation(segments, stroke, originalVisual, duration, segmentContainer);
            }
            catch (Exception)
            {
                StartSimpleFadeAnimation(originalVisual, stroke, opacity, duration);
            }
        }

        /// <summary>
        /// 创建墨迹分段
        /// </summary>
        private UIElement CreateStrokeSegment(Stroke originalStroke, int startIndex, int endIndex,
            bool isFirstSegment, bool isLastSegment)
        {
            try
            {
                var segmentPoints = new StylusPointCollection();
                for (int i = startIndex; i <= endIndex && i < originalStroke.StylusPoints.Count; i++)
                {
                    segmentPoints.Add(originalStroke.StylusPoints[i]);
                }

                if (segmentPoints.Count < 2) return null;

                var segmentStroke = new Stroke(segmentPoints)
                {
                    DrawingAttributes = originalStroke.DrawingAttributes.Clone()
                };

                var geometry = segmentStroke.GetGeometry();
                if (geometry == null) return null;

                var drawingAttribs = segmentStroke.DrawingAttributes;
                var isHighlighter = drawingAttribs.IsHighlighter;
                var opaqueColor = Color.FromArgb(255, drawingAttribs.Color.R, drawingAttribs.Color.G, drawingAttribs.Color.B);

                if (IsLaserStroke(originalStroke))
                {
                    return CreateLaserStrokeVisual(segmentStroke);
                }

                var path = new Path
                {
                    Data = geometry,
                    Stroke = new SolidColorBrush(opaqueColor),
                    StrokeThickness = drawingAttribs.Width,
                    StrokeStartLineCap = isFirstSegment ? (isHighlighter ? PenLineCap.Flat : PenLineCap.Round) : PenLineCap.Flat,
                    StrokeEndLineCap = isLastSegment ? (isHighlighter ? PenLineCap.Flat : PenLineCap.Round) : PenLineCap.Flat,
                    StrokeLineJoin = isHighlighter ? PenLineJoin.Miter : PenLineJoin.Round,
                    Fill = isHighlighter ? new SolidColorBrush(opaqueColor) : null,
                    Opacity = 1.0,
                    UseLayoutRounding = false,
                    SnapsToDevicePixels = false
                };

                return path;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>
        /// 开始分段渐隐动画
        /// </summary>
        private void StartSegmentedFadeAnimation(List<UIElement> segments, Stroke originalStroke, UIElement originalVisual, int totalDuration, FrameworkElement container)
        {
            CancelSegmentedAnimation(originalStroke);
            var state = new SegmentedAnimationState { Container = container };
            _segmentedAnimations[originalStroke] = state;

            try
            {
                var segmentDuration = CalculateOptimalSegmentDuration(totalDuration, segments.Count);
                var animationCurve = CreateAppleStyleAnimationCurve(segments.Count, totalDuration);

                var completedSegments = new HashSet<UIElement>();
                var totalSegments = segments.Count;

                for (int i = 0; i < segments.Count; i++)
                {
                    var segment = segments[i];

                    var delay = animationCurve[i];

                    var timer = new DispatcherTimer
                    {
                        Interval = TimeSpan.FromMilliseconds(delay)
                    };

                    EventHandler tickHandler = null;
                    tickHandler = (sender, e) =>
                    {
                        timer.Tick -= tickHandler;  // 解除订阅，打破循环引用
                        timer.Stop();
                        if (state.CleanedUp) return;

                        StartSingleSegmentFadeAnimation(segment, segmentDuration, () =>
                        {
                            if (state.CleanedUp) return;
                            lock (completedSegments)
                            {
                                completedSegments.Add(segment);

                                if (completedSegments.Count >= totalSegments)
                                {
                                    CleanupSegmentedAnimation(segments, originalStroke, originalVisual, container);
                                }
                            }
                        });
                    };
                    timer.Tick += tickHandler;
                    state.Timers.Add((timer, tickHandler));

                    timer.Start();
                }

                var safetyTimeout = totalDuration + (segments.Count * segmentDuration) + 500;
                var safetyTimer = new DispatcherTimer
                {
                    Interval = TimeSpan.FromMilliseconds(safetyTimeout)
                };

                EventHandler safetyTickHandler = null;
                safetyTickHandler = (sender, e) =>
                {
                    safetyTimer.Tick -= safetyTickHandler;  // 解除订阅，打破循环引用
                    safetyTimer.Stop();
                    CleanupSegmentedAnimation(segments, originalStroke, originalVisual, container);
                };
                safetyTimer.Tick += safetyTickHandler;
                state.SafetyTimer = safetyTimer;
                state.SafetyHandler = safetyTickHandler;

                safetyTimer.Start();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"分段渐隐动画失败: {ex}", LogHelper.LogType.Error);
                CleanupSegmentedAnimation(segments, originalStroke, originalVisual, container);
            }
        }

        /// <summary>
        /// 单个分段的渐隐动画
        /// </summary>
        private void StartSingleSegmentFadeAnimation(UIElement segment, int duration, Action onCompleted = null)
        {
            try
            {
                // 只使用透明度动画，保持墨迹原有粗细
                var fadeAnimation = new DoubleAnimation
                {
                    From = segment.Opacity,
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(duration),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseInOut } // 更平滑的缓动
                };

                // 添加动画完成事件
                if (onCompleted != null)
                {
                    EventHandler completedHandler = null;
                    completedHandler = (sender, e) =>
                    {
                        // 解除订阅，避免 lambda 闭包持有 fadeAnimation/segment
                        fadeAnimation.Completed -= completedHandler;
                        // 解除动画时钟，释放 AnimationClock
                        segment.BeginAnimation(UIElement.OpacityProperty, null);
                        onCompleted?.Invoke();
                    };
                    fadeAnimation.Completed += completedHandler;
                }

                // 只应用透明度动画，不改变墨迹大小
                segment.BeginAnimation(UIElement.OpacityProperty, fadeAnimation);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"单个分段渐隐动画失败: {ex}", LogHelper.LogType.Error);
                // 即使失败也要调用完成回调
                onCompleted?.Invoke();
            }
        }

        /// <summary>
        /// 清理分段动画
        /// </summary>
        private void CleanupSegmentedAnimation(List<UIElement> segments, Stroke originalStroke, UIElement originalVisual, FrameworkElement container)
        {
            try
            {
                CancelSegmentedAnimation(originalStroke);
                RemoveVisualFromHostPanel(container);

                OnAnimationCompleted(originalVisual, originalStroke);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"清理分段动画失败: {ex}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 简单渐隐动画（备用方案）
        /// </summary>
        private void StartSimpleFadeAnimation(UIElement visual, Stroke stroke, double currentOpacity, int duration)
        {
            try
            {
                var fadeAnimation = new DoubleAnimation
                {
                    From = currentOpacity,
                    To = 0.0,
                    Duration = TimeSpan.FromMilliseconds(duration),
                    EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseIn }
                };

                // 添加动画完成事件（OnAnimationCompleted 内部会解除动画时钟）
                EventHandler completedHandler = null;
                completedHandler = (sender, e) =>
                {
                    fadeAnimation.Completed -= completedHandler;
                    OnAnimationCompleted(visual, stroke);
                };
                fadeAnimation.Completed += completedHandler;
                visual.BeginAnimation(UIElement.OpacityProperty, fadeAnimation);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"简单渐隐动画失败: {ex}", LogHelper.LogType.Error);
                OnAnimationCompleted(visual, stroke);
            }
        }

        /// <summary>
        /// 计算墨迹的实际长度
        /// </summary>
        private double CalculateStrokeLength(StylusPointCollection points)
        {
            if (points.Count < 2) return 0;

            double totalLength = 0;
            for (int i = 1; i < points.Count; i++)
            {
                var p1 = points[i - 1].ToPoint();
                var p2 = points[i].ToPoint();
                totalLength += Math.Sqrt(Math.Pow(p2.X - p1.X, 2) + Math.Pow(p2.Y - p1.Y, 2));
            }
            return totalLength;
        }

        /// <summary>
        /// 根据墨迹特性计算最优分段数量 - 平衡速度与完整性
        /// </summary>
        private int CalculateOptimalSegmentCount(int pointCount, double strokeLength)
        {
            // 平衡速度与完整性，确保动画效果的同时提高速度
            const double PIXELS_PER_SEGMENT = 12.0; // 每段适中长度，平衡效果与速度
            const int MIN_SEGMENTS = 5; // 适当的最小分段数，确保动画效果
            const int MAX_SEGMENTS = 100; // 适中的最大分段数，平衡性能与效果

            // 根据长度计算基础分段数
            var lengthBasedSegments = Math.Max(MIN_SEGMENTS, (int)(strokeLength / PIXELS_PER_SEGMENT));

            // 根据点密度调整，平衡效果与速度
            var density = pointCount > 0 ? strokeLength / pointCount : 1;
            var densityFactor = Math.Max(0.4, Math.Min(2.5, density / 1.8));

            var finalSegments = (int)(lengthBasedSegments * densityFactor);

            // 对于短墨迹，确保至少有4个分段
            if (pointCount <= 5)
            {
                finalSegments = Math.Max(finalSegments, 4);
            }

            // 限制在合理范围内
            return Math.Min(MAX_SEGMENTS, Math.Max(MIN_SEGMENTS, finalSegments));
        }

        /// <summary>
        /// 计算最优的单段动画持续时间 - 平衡速度与完整性
        /// </summary>
        private int CalculateOptimalSegmentDuration(int totalDuration, int segmentCount)
        {
            var baseDuration = totalDuration / Math.Max(segmentCount, 1);
            var minDuration = Math.Max(20, (int)(totalDuration * 0.05));
            var maxDuration = Math.Max(50, (int)(totalDuration * 0.2));

            return Math.Max(minDuration, Math.Min(maxDuration, baseDuration));
        }

        private int[] CreateAppleStyleAnimationCurve(int segmentCount, int totalDuration)
        {
            var curve = new int[segmentCount];

            var availableTime = (int)(totalDuration * 0.6);
            var delayBetweenSegments = Math.Max(10, availableTime / Math.Max(segmentCount, 1));

            for (int i = 0; i < segmentCount; i++)
            {
                curve[i] = i * delayBetweenSegments;
            }

            return curve;
        }

        /// <summary>
        /// 动画完成后的统一处理
        /// </summary>
        private void OnAnimationCompleted(UIElement visual, Stroke stroke)
        {
            try
            {
                // 先解除动画时钟，释放 AnimationClock 持有的 fadeAnimation + Completed lambda 闭包（捕获 visual/stroke）
                // 不解除会导致 DoubleAnimation/EventHandler 无法被 GC 回收
                visual.BeginAnimation(UIElement.OpacityProperty, null);

                // 同样解除可能的缩放动画
                if (visual.RenderTransform is ScaleTransform scaleTransform)
                {
                    scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                }

                // 从父容器中移除墨迹
                RemoveVisualFromHostPanel(visual);

                // 清除 RenderTransform 引用
                visual.RenderTransform = null;

                RemoveStroke(stroke);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"渐隐动画完成后清理墨迹失败: {ex}", LogHelper.LogType.Error);
            }
        }
        #endregion
    }
}
