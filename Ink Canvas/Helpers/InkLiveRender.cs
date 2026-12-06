using System;
using System.Collections.Generic;
using System.Threading;
using System.Windows;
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
    /// 独立墨水渲染线程。与希沃 EasiNote 的 DynamicRendererThreadManager 同构：
    /// 主 UI 线程只把线段坐标投递过来，DrawingVisual 的创建与合成发生在墨水线程自己的
    /// VisualTarget 上，再经 HostVisual 合成进主窗口。这样实时墨迹不再依赖主线程的
    /// 渲染回调（CompositionTarget.Rendering），主线程卡或不卡都不再影响跟手程度。
    /// 由设置项 高级 → 多线程墨迹渲染 控制（Advanced.IsMultithreadedInkEnabled），关闭即回退主线程渲染。
    /// </summary>
    internal static class InkLiveRender
    {
        private const double ThicknessQuantization = 16.0;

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
        }

        private static Thread _thread;
        private static Dispatcher _dispatcher;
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
                    return SettingsManager.Settings?.Advanced?.IsMultithreadedInkEnabled == true;
                }
                catch
                {
                    return false;
                }
            }
        }

        internal static bool IsReady => _dispatcher != null && _root != null;

        /// <summary>
        /// 启动墨水线程并把它与宿主视觉（HostVisual）连接起来。
        /// 必须在宿主视觉已经进入主窗口视觉树之后调用。
        /// </summary>
        internal static void EnsureStarted(HostVisual hostVisual)
        {
            if (hostVisual == null || IsReady || _failed) return;
            lock (SyncRoot)
            {
                if (IsReady || _failed) return;

                var ready = new ManualResetEventSlim(false);
                var thread = new Thread(() => ThreadBody(hostVisual, ready))
                {
                    IsBackground = true,
                    Priority = ThreadPriority.Highest,
                    Name = "InkRenderThread"
                };
                thread.SetApartmentState(ApartmentState.STA);
                thread.Start();

                _thread = thread;
                // 1 秒内没起来就放弃，主线程渲染路径继续用老实现。
                if (!ready.Wait(1000))
                {
                    _failed = true;
                    System.Diagnostics.Debug.WriteLine("[InkLiveRender] 墨水线程启动超时，回退主线程渲染");
                }
            }
        }

        private static void ThreadBody(HostVisual hostVisual, ManualResetEventSlim ready)
        {
            try
            {
                _dispatcher = Dispatcher.CurrentDispatcher;
                var target = new VisualTarget(hostVisual);
                _root = new ContainerVisual();
                target.RootVisual = _root;
                ready.Set();
                Dispatcher.Run();
            }
            catch (Exception ex)
            {
                _failed = true;
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 墨水线程启动失败: " + ex);
                ready.Set();
            }
        }

        /// <summary>把线段投递到墨水线程。未就绪或已失败时返回 false，调用方回退主线程绘制。</summary>
        internal static bool Submit(object strokeKey, InkLiveSegment[] segments, Color color, bool replace)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || _root == null || strokeKey == null) return false;
            if (segments == null) segments = Array.Empty<InkLiveSegment>();

            var payload = segments;
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    try
                    {
                        DrawOnInkThread(strokeKey, payload, color, replace);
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
            try
            {
                dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
                {
                    try
                    {
                        DrawPredictionOnInkThread(strokeKey, payload, color);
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
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 预测投递失败: " + ex);
                return false;
            }
        }

        internal static void ClearPrediction(object strokeKey)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || strokeKey == null) return;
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

            int targetRenderTicks = isTranslucent ? 1 : 2;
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
                if (++frames >= targetRenderTicks) finish();
            };

            CompositionTarget.Rendering += onRendering;

            // 窗口静止时 CompositionTarget.Rendering 不会再来，用定时器兜底，避免副本永远留着。
            fallback = new DispatcherTimer(TimeSpan.FromMilliseconds(90), DispatcherPriority.Background,
                (s, e) => finish(), dispatcher);
            fallback.Start();
        }

        internal static void ClearStroke(object strokeKey)
        {
            var dispatcher = _dispatcher;
            if (dispatcher == null || strokeKey == null) return;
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
                    }
                }));
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine("[InkLiveRender] 清理失败: " + ex);
            }
        }

        private static StrokeLayerSlot EnsureStrokeSlot(object strokeKey)
        {
            if (StrokeSlots.TryGetValue(strokeKey, out var slot))
                return slot;

            var root = new ContainerVisual();
            var confirmed = new ContainerVisual();
            var prediction = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(prediction, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(prediction, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(prediction, CachingHint.Unspecified);

            root.Children.Add(confirmed);
            root.Children.Add(prediction);
            slot = new StrokeLayerSlot
            {
                Root = root,
                Confirmed = confirmed,
                Prediction = prediction
            };
            StrokeSlots[strokeKey] = slot;
            _root.Children.Add(root);
            return slot;
        }

        private static void DrawSegmentsToVisual(DrawingVisual visual, InkLiveSegment[] segments, Color color)
        {
            using (var dc = visual.RenderOpen())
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
        }

        private static void DrawOnInkThread(object strokeKey, InkLiveSegment[] segments, Color color, bool replace)
        {
            if (_root == null) return;
            if (RetiringKeys.Contains(strokeKey)) return;

            var slot = EnsureStrokeSlot(strokeKey);
            if (replace)
                slot.Confirmed.Children.Clear();

            if (segments.Length == 0) return;

            var visual = new DrawingVisual();
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.LowQuality);
            RenderOptions.SetEdgeMode(visual, EdgeMode.Unspecified);
            RenderOptions.SetCachingHint(visual, CachingHint.Unspecified);
            DrawSegmentsToVisual(visual, segments, color);
            slot.Confirmed.Children.Add(visual);
        }

        private static void DrawPredictionOnInkThread(object strokeKey, InkLiveSegment[] segments, Color color)
        {
            if (_root == null) return;
            if (RetiringKeys.Contains(strokeKey)) return;
            if (!StrokeSlots.TryGetValue(strokeKey, out var slot) || slot.Prediction == null) return;

            DrawSegmentsToVisual(slot.Prediction, segments, color);
        }

        private static SolidColorBrush GetBrush(Color color)
        {
            if (BrushCache.TryGetValue(color, out var brush)) return brush;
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
