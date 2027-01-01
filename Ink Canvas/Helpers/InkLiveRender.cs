using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Ink_Canvas.Windows.SettingsViews.Helpers;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 一条待绘制到墨水线程的实时墨迹线段。只携带普通数值，不携带任何 WPF 对象，
    /// 因此可以安全地跨线程投递。
    /// </summary>
    internal struct InkLiveSegment
    {
        public float X1;
        public float Y1;
        public float X2;
        public float Y2;
        public double Thickness;
        public bool IsDot;
    }

    /// <summary>
    /// 投递到墨水线程的一个触点。只含数值，不带 WPF 对象；Pressure 用于内部笔迹几何算法，
    /// Thickness 是内部算法不可用时回退直线段绘制所需的粗细（与主线程自绘保持一致）。
    /// </summary>
    internal struct InkLivePoint
    {
        public float X;
        public float Y;
        public float Pressure;
        public double Thickness;
    }

    /// <summary>一笔的绘制属性快照。墨水线程据此重建 DrawingAttributes，保证湿墨和定稿同源。</summary>
    internal struct InkLiveStrokeStyle
    {
        public Color Color;
        public float Opacity;
        public double Width;
        public double Height;
        public bool FitToCurve;
        public bool IgnorePressure;
        public bool IsHighlighter;
        public bool StylusTipRectangle;
    }

    /// <summary>
    /// 独立墨水渲染线程。与希沃 EasiNote 的 DynamicRendererThreadManager 同构：
    /// 主 UI 线程只把线段坐标投递过来，DrawingVisual 的创建与合成发生在墨水线程自己的
    /// VisualTarget 上，再经 HostVisual 合成进主窗口。这样实时墨迹不再依赖主线程的
    /// 渲染回调（CompositionTarget.Rendering），主线程卡或不卡都不再影响跟手程度。
    /// 由设置项 高级 → 多线程墨迹渲染 控制（Advanced.IsMultithreadedInkEnabled），关闭即回退主线程渲染。
    /// </summary>
    internal static class InkLiveRender
    {
        private const double ThicknessQuantization = 16.0;
        private const int MaxPenCacheEntries = 512;
        private const int MaxBrushCacheEntries = 256;

        private static readonly object SyncRoot = new object();
        private static readonly Dictionary<object, StrokeLayerSlot> StrokeSlots =
            new Dictionary<object, StrokeLayerSlot>();
        private static readonly HashSet<object> RetiringKeys = new HashSet<object>();
        private static readonly Dictionary<(Color Color, int ThicknessSixteenths), Pen> PenCache =
            new Dictionary<(Color, int), Pen>();
        private static readonly Dictionary<Color, SolidColorBrush> BrushCache =
            new Dictionary<Color, SolidColorBrush>();

        private sealed class StrokeLayerSlot
        {
            public ContainerVisual Root;
            public ContainerVisual Confirmed;
            public DrawingVisual Prediction;
            /// <summary>墨水线程上重建的笔属性，供 WPF 内部笔迹几何算法使用。</summary>
            public DrawingAttributes Attributes;
            public Color StyleColor;
            /// <summary>上一批的最后一个点，用来和下一批接上，避免笔画中途断开。</summary>
            public StylusPoint? LastPoint;
        }

        private static Thread _thread;
        private static Dispatcher _dispatcher;
        private static VisualTarget _target;
        private static ContainerVisual _root;
        private static bool _failed;

        /// <summary>
        /// 由设置项 高级 → 多线程墨迹渲染 控制（Advanced.IsMultithreadedInkEnabled）。
        /// 默认关闭，关闭时实时笔迹回退主线程自绘。
        /// </summary>
        internal static bool Enabled
        {
            get
            {
                try
                {
                    return InkWetInkRouteResolver.ResolveMultithreadedRealtimeRendering(
                        SettingsManager.Settings);
                }
                catch
                {
                    return false;
                }
            }
        }

        internal static bool IsReady => _dispatcher != null && _root != null;

        private static long _submittedBatches;
        private static long _flushedBatches;
        private static int _liveSlots;

        /// <summary>HUD 用的墨水线程状态：是否就绪、是否失败、提交/绘制批次与待处理数量。</summary>
        internal static string DescribeState()
        {
            if (_failed && !IsReady) return "启动失败";
            if (IsReady)
            {
                int pending;
                lock (PendingSync) pending = PendingBatches.Count;
                return $"就绪 {Interlocked.Read(ref _submittedBatches)}/{Interlocked.Read(ref _flushedBatches)} "
                    + $"待{pending} 槽{Volatile.Read(ref _liveSlots)}";
            }
            return _thread != null && _thread.IsAlive ? "启动中" : "未启动";
        }

        /// <summary>
        /// 启动墨水线程并把它与宿主视觉（HostVisual）连接起来。
        /// 必须在宿主视觉已经进入主窗口视觉树之后调用。
        /// </summary>
        /// <param name="forceRetry">用户显式重新开启开关时允许重试一次失败/超时的启动。</param>
        internal static void EnsureStarted(HostVisual hostVisual, bool forceRetry = false)
        {
            if (hostVisual == null) return;
            if (IsReady) return;
            lock (SyncRoot)
            {
                if (IsReady) return;
                // 线程已存在且仍在启动中：不要重复创建。
                if (_thread != null && _thread.IsAlive) return;
                if (_failed && !forceRetry) return;
                _failed = false;

                using var ready = new ManualResetEventSlim(false);
                var thread = new Thread(() => ThreadBody(hostVisual, ready))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.Highest,
                    Name = "InkRenderThread"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

                _thread = thread;
                // 启动期冷加载可能超过 1 秒，放宽到 3 秒；若仍未就绪先标记失败但不阻断后续自然就绪。
                if (!ready.Wait(3000))
                {
                    if (!IsReady)
                        _failed = true;
                    LogHelper.WriteLogToFile(
                        "[InkLiveRender] 墨水线程启动超过 3 秒，暂回退主线程渲染（后台就绪后将自动切回）",
                        LogHelper.LogType.Warning);
                }
            }
        }

        internal static void Shutdown()
        {
            Thread thread;
            Dispatcher dispatcher;
            lock (SyncRoot)
            {
                thread = _thread;
                dispatcher = _dispatcher;
                _thread = null;
                _dispatcher = null;
                _root = null;
                _failed = false;
            }

            try
            {
                if (dispatcher != null && !dispatcher.HasShutdownStarted)
                {
                    dispatcher.BeginInvokeShutdown(DispatcherPriority.Normal);
                }
            }
            catch { }

            if (thread != null && thread.IsAlive && thread != Thread.CurrentThread)
            {
                try { thread.Join(500); } catch { }
            }

            lock (PendingSync)
            {
                PendingBatches.Clear();
                PendingPredictions.Clear();
                PostedPredictions.Clear();
            }

            lock (SyncRoot)
            {
                StrokeSlots.Clear();
                RetiringKeys.Clear();
                PenCache.Clear();
                BrushCache.Clear();
            }
        }

        private static void ThreadBody(HostVisual hostVisual, ManualResetEventSlim ready)
        {
            VisualTarget target = null;
            try
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                target = new VisualTarget(hostVisual);
                var root = new ContainerVisual();
                target.RootVisual = root;
                _target = target;
                _root = root;
                _failed = false;

                ready.Set();
                Dispatcher.Run();
            }
            catch (ObjectDisposedException)
            {
                // EnsureStarted 超时后释放了 ready；线程已初始化完成，继续运行消息循环。
                if (_root != null)
                {
                    try { Dispatcher.Run(); }
                    catch { }
                }
            }
            catch (Exception ex)
            {
                _failed = true;
                LogHelper.WriteLogToFile(
                    "[InkLiveRender] 墨水线程启动失败: " + ex.Message,
                    LogHelper.LogType.Warning);
                try { ready.Set(); }
                catch (ObjectDisposedException) { }
            }
            finally
            {
                if (ReferenceEquals(_target, target))
                    _target = null;
                try { target?.Dispose(); }
                catch { }
            }
        }

        private sealed class PendingBatch
        {
            public readonly List<InkLivePoint[]> Batches = new List<InkLivePoint[]>();
            public InkLiveStrokeStyle Style;
            public bool Replace;
            public bool Posted;
            /// <summary>这一批第一次入队的 QPC 时刻，用于 HUD 统计墨水线程排队延迟。</summary>
            public long FirstSubmitTicks;
        }

        /// <summary>
        /// 同一笔在同一个墨水线程调度周期内的多次投递合并成一次绘制。
        /// 高回报率设备每帧可能产生上百条线段，逐条 new DrawingVisual 会让墨水线程和
        /// 合成器负担随笔画长度快速累积（表现为连续书写后越来越卡）。
        /// </summary>
        private static readonly Dictionary<object, PendingBatch> PendingBatches =
            new Dictionary<object, PendingBatch>();
        private static readonly Dictionary<object, (InkLiveSegment[] Segments, Color Color)> PendingPredictions =
            new Dictionary<object, (InkLiveSegment[], Color)>();
        private static readonly HashSet<object> PostedPredictions = new HashSet<object>();
        private static readonly object PendingSync = new object();

        /// <summary>把触点投递到墨水线程。未就绪或已失败时返回 false，调用方回退主线程绘制。</summary>
        internal static bool Submit(object strokeKey, InkLivePoint[] points, InkLiveStrokeStyle style, bool replace)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || _root == null || strokeKey == null) return false;

            var payload = points ?? Array.Empty<InkLivePoint>();
            bool needPost;
            lock (PendingSync)
            {
                if (!PendingBatches.TryGetValue(strokeKey, out var pending))
                {
                    pending = new PendingBatch();
                    PendingBatches[strokeKey] = pending;
                }

                if (replace)
                {
                    pending.Batches.Clear();
                    pending.Replace = true;
                }
                if (payload.Length > 0)
                {
                    if (pending.Batches.Count == 0)
                        pending.FirstSubmitTicks = System.Diagnostics.Stopwatch.GetTimestamp();
                    pending.Batches.Add(payload);
                }
                pending.Style = style;

                needPost = !pending.Posted;
                if (needPost) pending.Posted = true;
            }

            if (payload.Length > 0)
                Interlocked.Increment(ref _submittedBatches);

            if (!needPost) return true;

            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    try
                    {
                        FlushPendingBatch(strokeKey);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("[InkLiveRender] 绘制失败: " + ex);
                    }
                }));
                return true;
            }
            catch (Exception ex)
            {
                lock (PendingSync) PendingBatches.Remove(strokeKey);
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 投递失败: " + ex);
                return false;
            }
        }

        /// <summary>单独更新墨水线程上的瞬时预测段，不重绘已确认的笔画段落。</summary>
        internal static bool SubmitPrediction(object strokeKey, InkLiveSegment[] segments, Color color)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || _root == null || strokeKey == null) return false;

            var payload = segments ?? Array.Empty<InkLiveSegment>();
            bool needPost;
            lock (PendingSync)
            {
                // 预测只画最新一帧，直接覆盖上一条未处理的预测。
                PendingPredictions[strokeKey] = (payload, color);
                needPost = PostedPredictions.Add(strokeKey);
            }

            if (!needPost) return true;

            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    try
                    {
                        FlushPendingPrediction(strokeKey);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine("[InkLiveRender] 预测绘制失败: " + ex);
                    }
                }));
                return true;
            }
            catch (Exception ex)
            {
                lock (PendingSync)
                {
                    PendingPredictions.Remove(strokeKey);
                    PostedPredictions.Remove(strokeKey);
                }
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 预测投递失败: " + ex);
                return false;
            }
        }

        internal static void ClearPrediction(object strokeKey)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || strokeKey == null) return;
            lock (PendingSync)
            {
                PendingPredictions.Remove(strokeKey);
                PostedPredictions.Remove(strokeKey);
            }
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    if (!StrokeSlots.TryGetValue(strokeKey, out var slot) || slot.Prediction == null) return;
                    using (slot.Prediction.RenderOpen())
                    {
                    }
                }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 清除预测失败: " + ex);
            }
        }

        internal static bool ShouldCompleteDeferredClear(
            TimeSpan renderingTime,
            ref TimeSpan lastRenderingTime,
            ref int uniqueFrames,
            int targetUniqueFrames,
            long startTimestamp,
            long nowTimestamp,
            double minElapsedMs)
        {
            if (renderingTime != TimeSpan.MinValue && renderingTime == lastRenderingTime)
                return false;

            lastRenderingTime = renderingTime;
            uniqueFrames++;
            if (uniqueFrames < targetUniqueFrames)
                return false;

            if (minElapsedMs > 0.0)
            {
                double elapsedMs = (nowTimestamp - startTimestamp) * 1000.0
                    / System.Diagnostics.Stopwatch.Frequency;
                if (elapsedMs < minElapsedMs)
                    return false;
            }

            return true;
        }

        /// <summary>
        /// 等主线程真正完成提交帧渲染后再移除实时副本，消除抬笔交接时的单帧闪断/闪烁。
        /// 预测尾巴会立刻清除，只保留已确认笔身到 WPF 渲染完成之后再卸载。
        /// </summary>
        internal static void ClearStrokeDeferred(object strokeKey, bool isTranslucent = false)
        {
            if (strokeKey == null) return;
            if (!IsReady) return;

            ClearPrediction(strokeKey);

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                ClearStroke(strokeKey);
                return;
            }

            if (!dispatcher.CheckAccess())
            {
                dispatcher.BeginInvoke(
                    new Action(() => ClearStrokeDeferred(strokeKey, isTranslucent)),
                    DispatcherPriority.Render);
                return;
            }

            // 标记该 key 进入退出序列：如果排队中的晚到绘制到达，不再新建容器残留。
            var inkDispatcher = _dispatcher;
            inkDispatcher?.BeginInvoke(DispatcherPriority.Render, new Action(() => RetiringKeys.Add(strokeKey)));

            int targetRenderTicks = isTranslucent ? 1 : 3;
            double minElapsedMs = isTranslucent ? 0.0 : 40.0;
            int fallbackMs = isTranslucent ? 90 : 160;
            long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            TimeSpan lastRenderingTime = TimeSpan.MinValue;
            int frames = 0;
            EventHandler onRendering = null;
            bool finished = false;
            DispatcherTimer fallback = null;

            Action finish = () =>
            {
                if (finished) return;
                finished = true;
                if (onRendering != null) CompositionTarget.Rendering -= onRendering;
                if (fallback != null) fallback.Stop();
                // 等当前 Render 管线（优先级 7）彻底把提交笔画刷到合成表面之后再在墨水线程删副本；
                // 使用 Loaded（优先级 6，紧随 Render 且高于 Input 5）避免连续快写时被输入事件饿死导致荧光笔双层叠暗。
                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                    ClearStroke(strokeKey);
                else
                    dispatcher.BeginInvoke(new Action(() => ClearStroke(strokeKey)), DispatcherPriority.Loaded);
            };

            onRendering = (s, e) =>
            {
                TimeSpan renderingTime = e is RenderingEventArgs rea ? rea.RenderingTime : TimeSpan.MinValue;
                if (ShouldCompleteDeferredClear(
                    renderingTime,
                    ref lastRenderingTime,
                    ref frames,
                    targetRenderTicks,
                    startTimestamp,
                    System.Diagnostics.Stopwatch.GetTimestamp(),
                    minElapsedMs))
                {
                    finish();
                }
            };

            CompositionTarget.Rendering += onRendering;

            // 窗口静止时 CompositionTarget.Rendering 不会再来，用定时器兜底，避免副本永远留着。
            fallback = new DispatcherTimer(TimeSpan.FromMilliseconds(fallbackMs), DispatcherPriority.Background,
                (s, e) => finish(), dispatcher);
            fallback.Start();
        }

        internal static void ClearStroke(object strokeKey)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || strokeKey == null) return;
            lock (PendingSync)
            {
                PendingBatches.Remove(strokeKey);
                PendingPredictions.Remove(strokeKey);
                PostedPredictions.Remove(strokeKey);
            }
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    RetiringKeys.Remove(strokeKey);
                    if (_root == null) return;
                    if (StrokeSlots.TryGetValue(strokeKey, out var slot))
                    {
                        StrokeSlots.Remove(strokeKey);
                        _root.Children.Remove(slot.Root);
                        Interlocked.Decrement(ref _liveSlots);
                    }
                }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 清理失败: " + ex);
            }
        }

        private static StrokeLayerSlot EnsureStrokeSlot(object strokeKey, InkLiveStrokeStyle style)
        {
            if (StrokeSlots.TryGetValue(strokeKey, out var slot))
                return slot;

            var root = new ContainerVisual();
            var confirmed = new ContainerVisual();
            var prediction = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(prediction, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(prediction, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(prediction, CachingHint.Unspecified);

            var attributes = new DrawingAttributes
            {
                Color = Color.FromArgb(255, style.Color.R, style.Color.G, style.Color.B),
                Width = style.Width,
                Height = style.Height,
                FitToCurve = style.FitToCurve,
                IgnorePressure = style.IgnorePressure,
                IsHighlighter = style.IsHighlighter,
                StylusTip = style.StylusTipRectangle ? StylusTip.Rectangle : StylusTip.Ellipse
            };

            root.Children.Add(confirmed);
            root.Children.Add(prediction);
            slot = new StrokeLayerSlot
            {
                Root = root,
                Confirmed = confirmed,
                Prediction = prediction,
                Attributes = attributes,
                StyleColor = style.Color
            };
            root.Opacity = ClampOpacity(style.Opacity);
            StrokeSlots[strokeKey] = slot;
            _root.Children.Add(root);
            Interlocked.Increment(ref _liveSlots);
            return slot;
        }

        private static float ClampOpacity(float opacity)
        {
            if (!float.IsFinite(opacity))
                return 1f;
            return Math.Clamp(opacity, 0f, 1f);
        }

        private static void DrawSegmentsToContext(DrawingContext dc, InkLiveSegment[] segments, Color color)
        {
            for (var i = 0; i < segments.Length; i++)
            {
                var segment = segments[i];
                if (segment.IsDot)
                {
                    dc.DrawEllipse(GetBrush(color), null, new Point(segment.X1, segment.Y1),
                        segment.Thickness / 2, segment.Thickness / 2);
                }
                else
                {
                    dc.DrawLine(GetPen(color, segment.Thickness),
                        new Point(segment.X1, segment.Y1),
                        new Point(segment.X2, segment.Y2));
                }
            }
        }

        private static DrawingVisual CreateSegmentVisual()
        {
            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(visual, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(visual, CachingHint.Unspecified);
            return visual;
        }

        /// <summary>墨水线程上把这一轮排队的触点合并成一次绘制（每批只新增一个 DrawingVisual）。</summary>
        private static void FlushPendingBatch(object strokeKey)
        {
            if (_root == null) return;

            List<InkLivePoint[]> batches;
            InkLiveStrokeStyle style;
            bool replace;
            long firstSubmitTicks;
            lock (PendingSync)
            {
                if (!PendingBatches.TryGetValue(strokeKey, out var pending)) return;
                PendingBatches.Remove(strokeKey);
                batches = pending.Batches;
                style = pending.Style;
                replace = pending.Replace;
                firstSubmitTicks = pending.FirstSubmitTicks;
            }

            if (firstSubmitTicks > 0)
                InkLatencyStats.ReportInkThreadQueue(
                    InkLatencyStats.TicksToMilliseconds(
                        System.Diagnostics.Stopwatch.GetTimestamp() - firstSubmitTicks));

            if (RetiringKeys.Contains(strokeKey)) return;

            var slot = EnsureStrokeSlot(strokeKey, style);
            slot.Root.Opacity = ClampOpacity(style.Opacity);
            slot.StyleColor = style.Color;
            if (replace)
            {
                slot.Confirmed.Children.Clear();
                slot.LastPoint = null;
            }

            if (batches.Count == 0) return;

            var points = MergeBatches(batches);
            if (points.Length == 0) return;

            long drawStart = System.Diagnostics.Stopwatch.GetTimestamp();

            // 优先用 WPF 内部笔迹几何算法（与 InkPresenter 同源），内部 API 不可用才回退直线段。
            Geometry geometry = null;
            if (InkStrokeGeometry.IsAvailable)
                geometry = TryBuildGeometry(slot, points);

            var visual = CreateSegmentVisual();
            using (var dc = visual.RenderOpen())
            {
                if (geometry != null)
                    dc.DrawGeometry(GetBrush(slot.StyleColor), null, geometry);
                else
                    DrawPointsFallback(dc, slot, points);
            }
            slot.Confirmed.Children.Add(visual);

            var last = points[points.Length - 1];
            slot.LastPoint = new StylusPoint(last.X, last.Y, ClampPressure(last.Pressure));

            Interlocked.Increment(ref _flushedBatches);
            InkLatencyStats.ReportInkThreadDraw(
                InkLatencyStats.TicksToMilliseconds(
                    System.Diagnostics.Stopwatch.GetTimestamp() - drawStart));
        }

        private static InkLivePoint[] MergeBatches(List<InkLivePoint[]> batches)
        {
            var total = 0;
            for (var i = 0; i < batches.Count; i++) total += batches[i].Length;
            if (total == 0) return Array.Empty<InkLivePoint>();

            var merged = new InkLivePoint[total];
            var offset = 0;
            for (var i = 0; i < batches.Count; i++)
            {
                batches[i].CopyTo(merged, offset);
                offset += batches[i].Length;
            }
            return merged;
        }

        /// <summary>用 WPF 内部 StrokeNodeIterator / StrokeRenderer 算这一段笔迹的轮廓。</summary>
        private static Geometry TryBuildGeometry(StrokeLayerSlot slot, InkLivePoint[] points)
        {
            try
            {
                var stylusPoints = new StylusPointCollection();
                if (slot.LastPoint.HasValue
                    && (points.Length == 0
                        || Math.Abs(slot.LastPoint.Value.X - points[0].X) > 0.001
                        || Math.Abs(slot.LastPoint.Value.Y - points[0].Y) > 0.001))
                    stylusPoints.Add(slot.LastPoint.Value);
                for (var i = 0; i < points.Length; i++)
                    stylusPoints.Add(new StylusPoint(points[i].X, points[i].Y, ClampPressure(points[i].Pressure)));
                if (stylusPoints.Count == 1)
                    stylusPoints.Add(stylusPoints[0]);

                var geometry = InkStrokeGeometry.BuildGeometry(stylusPoints, slot.Attributes);
                if (geometry != null && geometry.CanFreeze) geometry.Freeze();
                return geometry;
            }
            catch (Exception ex)
            {
                // 内部 API 在个别输入下可能抛异常；回退直线段但必须留下证据，不能静默。
                LogHelper.WriteLogToFile(
                    "[墨水线程] 笔迹几何计算失败，已回退直线段: " + ex.Message,
                    LogHelper.LogType.Warning);
                return null;
            }
        }

        /// <summary>内部几何算法不可用时的回退：按点段画直线/圆点，与主线程自绘口径一致。</summary>
        private static void DrawPointsFallback(DrawingContext dc, StrokeLayerSlot slot, InkLivePoint[] points)
        {
            Point? previous = slot.LastPoint.HasValue
                ? new Point(slot.LastPoint.Value.X, slot.LastPoint.Value.Y)
                : (Point?)null;

            for (var i = 0; i < points.Length; i++)
            {
                var current = new Point(points[i].X, points[i].Y);
                var thickness = points[i].Thickness;
                if (previous.HasValue && (previous.Value.X != current.X || previous.Value.Y != current.Y))
                    dc.DrawLine(GetPen(slot.StyleColor, thickness), previous.Value, current);
                else
                    dc.DrawEllipse(GetBrush(slot.StyleColor), null, current, thickness / 2, thickness / 2);
                previous = current;
            }
        }

        private static float ClampPressure(float pressure)
        {
            if (pressure < 0f) return 0f;
            if (pressure > 1f) return 1f;
            return pressure;
        }

        private static void FlushPendingPrediction(object strokeKey)
        {
            InkLiveSegment[] segments;
            Color color;
            lock (PendingSync)
            {
                PostedPredictions.Remove(strokeKey);
                if (!PendingPredictions.TryGetValue(strokeKey, out var pending)) return;
                PendingPredictions.Remove(strokeKey);
                segments = pending.Segments;
                color = pending.Color;
            }

            if (_root == null) return;
            if (RetiringKeys.Contains(strokeKey)) return;
            if (!StrokeSlots.TryGetValue(strokeKey, out var slot) || slot.Prediction == null) return;

            using (var dc = slot.Prediction.RenderOpen())
                DrawSegmentsToContext(dc, segments, color);
        }

        private static SolidColorBrush GetBrush(Color color)
        {
            if (BrushCache.TryGetValue(color, out var brush)) return brush;
            if (BrushCache.Count >= MaxBrushCacheEntries)
                BrushCache.Clear();
            brush = new SolidColorBrush(color);
            if (brush.CanFreeze) brush.Freeze();
            BrushCache[color] = brush;
            return brush;
        }

        private static Pen GetPen(Color color, double thickness)
        {
            var thicknessSixteenths = Math.Max(1, (int)Math.Round(thickness * ThicknessQuantization));
            var key = (color, thicknessSixteenths);
            if (PenCache.TryGetValue(key, out var pen)) return pen;

            if (PenCache.Count >= MaxPenCacheEntries)
                PenCache.Clear();
            pen = new Pen(GetBrush(color), thicknessSixteenths / ThicknessQuantization)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
            if (pen.CanFreeze) pen.Freeze();
            PenCache[key] = pen;
            return pen;
        }
    }
}
