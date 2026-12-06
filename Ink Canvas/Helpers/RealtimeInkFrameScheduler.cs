using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas.Helpers
{
    internal static class RealtimeInkFrameScheduler
    {
        private enum RedrawRequestKind
        {
            Normal,
            Force
        }

        // A value type avoids one heap allocation per dirty StrokeVisual per frame.
        private struct PendingRedraw
        {
            public RedrawRequestKind Kind;
            public long RequestedAt;
            public int Gen0CollectionCountStart;
            public int Gen1CollectionCountStart;
            public int Gen2CollectionCountStart;
        }

        // Swap the two dictionaries at frame start so requests arriving during redraw
        // are collected separately without copying every dirty visual into a list.
        private static Dictionary<StrokeVisual, PendingRedraw> PendingRedraws =
            new Dictionary<StrokeVisual, PendingRedraw>();
        private static Dictionary<StrokeVisual, PendingRedraw> PendingSnapshot =
            new Dictionary<StrokeVisual, PendingRedraw>();

        // Track the earliest request as entries arrive, avoiding a full extra scan
        // of every dirty visual at the start of each rendering frame.
        private static StrokeVisual PendingEarliestVisual;
        private static long PendingEarliestRequestedAt;

        private static readonly Action GlobalDispatcherProbeAction = CompleteGlobalDispatcherProbe;

        private static DispatcherOperation GlobalDispatcherProbeOperation;

        private static long GlobalProbeStartedAt;
        private static double GlobalProbeDelayMs;

        private static bool IsRenderingSubscribed;
        private static long LastRenderingAt;
        private static long LastKickAt;

        // ---- 帧率诊断（按秒聚合） ----
        private static int _diagFrameCount;
        private static double _diagIntervalSumMs;
        private static double _diagIntervalMaxMs;
        private static double _diagWorkSumMs;
        private static long _diagWindowStartAt;

        private static void AccumulateFrameDiagnostics(double intervalMs, double workMs)
        {
            // intervalMs == 0 表示距上一帧超过 100ms（中间空闲/断流），不计入连续帧统计。
            if (intervalMs <= 0) return;

            long now = Stopwatch.GetTimestamp();
            if (_diagWindowStartAt == 0L) _diagWindowStartAt = now;

            _diagFrameCount++;
            _diagIntervalSumMs += intervalMs;
            if (intervalMs > _diagIntervalMaxMs) _diagIntervalMaxMs = intervalMs;
            _diagWorkSumMs += workMs;

            if (now - _diagWindowStartAt < Stopwatch.Frequency) return;

            LogHelper.WriteLogToFile(
                $"[诊断] 墨迹帧 1秒 {_diagFrameCount} 帧 平均间隔={_diagIntervalSumMs / Math.Max(1, _diagFrameCount):F1}ms "
                + $"最大={_diagIntervalMaxMs:F1}ms 平均自绘={_diagWorkSumMs / Math.Max(1, _diagFrameCount):F2}ms",
                LogHelper.LogType.Trace);

            _diagFrameCount = 0;
            _diagIntervalSumMs = 0;
            _diagIntervalMaxMs = 0;
            _diagWorkSumMs = 0;
            _diagWindowStartAt = now;
        }
        private static int ActiveStrokeSessions;
        private static int IdleEmptyFrameCount;
        private static bool FrameKickPending;

        // 实时墨迹脏标记入队计数器:每次 RequestRedraw/RequestForceRedraw/Flush 都 +1。
        // HUD 每帧读取此值,然后清零,得到该帧时间窗内的入帧数(即墨迹帧率)。
        // 用 Interlocked 保证跨线程安全;UI 线程 + 触屏线程均会写。
        private static int _inkTickCount;

        /// <summary>
        /// 上报一次墨迹入帧(供 StrokeVisual.Redraw/ForceRedraw 等任何路径调用)。
        /// 每次入队计数 +1，且不绑定特定渲染管线:无论新旧墨迹系统,只要 StrokeVisual 重绘就 +1。
        /// </summary>
        internal static void RecordInkTick()
        {
            Interlocked.Increment(ref _inkTickCount);
        }

        /// <summary>
        /// 取走并清零自上次读取以来的入帧计数。
        /// HUD 周期调用,得到该周期内的墨迹入帧数。
        /// </summary>
        internal static int TakeInkTickCount()
        {
            return Interlocked.Exchange(ref _inkTickCount, 0);
        }

        /// <summary>
        /// 读取当前累计入帧计数(不清零),用于诊断。
        /// </summary>
        internal static int PeekInkTickCount()
        {
            return Volatile.Read(ref _inkTickCount);
        }

        /// <summary>
        /// 每次 CompositionTarget.Rendering 真正出帧时触发。
        /// 第一个参数为渲染时刻的 Stopwatch 时间戳；第二个参数为该次渲染对应的 FrameWait 延迟（毫秒），无脏墨迹时为 0。
        /// 用于实时 FPS / 提交延迟 HUD；订阅开销极小。
        /// </summary>
        internal static event Action<long, double> RenderingSampleAvailable;

        // Input-side coalesce window: multiple TouchMove requests within this window
        // share one render pass without forcing another kick.
        // Keep timing comparisons in Stopwatch ticks to avoid floating-point conversion
        // on every touch sample entering the scheduler.
        private static readonly long CoalesceWindowTicks = Stopwatch.Frequency / 100;
        // If Rendering has not run for this long while dirty, force another kick.
        private static readonly long StalledRenderKickTicks = Stopwatch.Frequency * 24 / 1000;
        // Keep a short warm subscription after strokes go idle, then unbind.
        private const int IdleEmptyFrameUnbindThreshold = 2;

        public static void BeginStrokeSession()
        {
            var wasIdle = ActiveStrokeSessions == 0;
            ActiveStrokeSessions++;
            EnsureRenderingSubscribed();
            if (wasIdle)
            {
                // Reset stall clocks so the first dirty request of a new stroke session
                // always takes the immediate-kick path.
                LastKickAt = 0;
                IdleEmptyFrameCount = 0;
                FrameKickPending = false;
            }
        }

        public static void EndStrokeSession()
        {
            if (ActiveStrokeSessions > 0)
                ActiveStrokeSessions--;
            if (ActiveStrokeSessions == 0)
                UnsubscribeIfIdle();
        }

        public static void RequestRedraw(StrokeVisual strokeVisual)
        {
            Request(strokeVisual, RedrawRequestKind.Normal);
        }

        public static void RequestForceRedraw(StrokeVisual strokeVisual)
        {
            Request(strokeVisual, RedrawRequestKind.Force);
        }

        public static void Flush()
        {
            if (PendingRedraws.Count == 0)
                return;

            DrainPendingBatchNow();
            UnsubscribeIfIdle();
        }

        public static void Flush(StrokeVisual strokeVisual, bool forceRedraw = false)
        {
            if (strokeVisual == null)
                return;

            var requestKind = forceRedraw ? RedrawRequestKind.Force : RedrawRequestKind.Normal;
            if (PendingRedraws.TryGetValue(strokeVisual, out var pending))
            {
                if (pending.Kind == RedrawRequestKind.Force)
                    requestKind = RedrawRequestKind.Force;
                if (pending.RequestedAt != 0L)
                {
                    RealtimeInkPerformanceMonitor.RecordFrameWait(
                        strokeVisual,
                        Stopwatch.GetTimestamp() - pending.RequestedAt,
                        pending.Gen0CollectionCountStart,
                        pending.Gen1CollectionCountStart,
                        pending.Gen2CollectionCountStart,
                        GlobalProbeDelayMs,
                        0);
                }
                PendingRedraws.Remove(strokeVisual);
                if (ReferenceEquals(PendingEarliestVisual, strokeVisual))
                    RecalculatePendingEarliest();
            }

            UnsubscribeIfIdle();
            ExecuteRedraw(strokeVisual, requestKind);
            // Flush 也是一次墨迹入帧:笔尖起跳/收尾即应计 1 帧。
        }

        public static void Cancel(StrokeVisual strokeVisual)
        {
            if (strokeVisual == null)
                return;

            if (PendingRedraws.Remove(strokeVisual)
                && ReferenceEquals(PendingEarliestVisual, strokeVisual))
                RecalculatePendingEarliest();
            UnsubscribeIfIdle();
        }

        public static void Clear()
        {
            PendingRedraws.Clear();
            PendingSnapshot.Clear();
            PendingEarliestVisual = null;
            PendingEarliestRequestedAt = 0L;
            LastRenderingAt = 0L;
            LastKickAt = 0L;
            ActiveStrokeSessions = 0;
            IdleEmptyFrameCount = 0;
            FrameKickPending = false;
            StopPump();
            GlobalProbeDelayMs = 0;
            GlobalProbeStartedAt = 0;
            if (GlobalDispatcherProbeOperation?.Status == DispatcherOperationStatus.Pending)
                GlobalDispatcherProbeOperation.Abort();
            GlobalDispatcherProbeOperation = null;
            if (!IsRenderingSubscribed)
                return;

            CompositionTarget.Rendering -= OnRendering;
            IsRenderingSubscribed = false;
        }

        private static void Request(StrokeVisual strokeVisual, RedrawRequestKind requestKind)
        {
            if (strokeVisual == null)
                return;

            if (InkLiveRender.Enabled && InkLiveRender.IsReady)
            {
                if (PendingRedraws.TryGetValue(strokeVisual, out var existing))
                {
                    if (existing.Kind == RedrawRequestKind.Force)
                        requestKind = RedrawRequestKind.Force;
                    PendingRedraws.Remove(strokeVisual);
                    if (ReferenceEquals(PendingEarliestVisual, strokeVisual))
                        RecalculatePendingEarliest();
                }

                ExecuteRedraw(strokeVisual, requestKind);
                return;
            }

            var now = Stopwatch.GetTimestamp();

            // 每次 RequestRedraw 调用都计 1 帧"墨迹入帧"。
            // 即便 Coalesce 窗口内重复调用命中已 dirty 路径,这里也照样入帧:
            // 每次入队都 +1，保持墨迹入帧计数语义一致。
            // 注意:真正的"墨迹帧率"计数已转移到 StrokeVisual.Redraw 入口,
            // 这里仅保留事件 raise 以便其他订阅者使用。

            if (PendingRedraws.TryGetValue(strokeVisual, out var pending))
            {
                if (requestKind == RedrawRequestKind.Force && pending.Kind != RedrawRequestKind.Force)
                {
                    pending.Kind = RedrawRequestKind.Force;
                    PendingRedraws[strokeVisual] = pending;
                }

                // Already dirty: re-kick only if the render loop looks stalled.
                // A false result guarantees Rendering is already subscribed, so no
                // per-contact EnsureRenderingSubscribed call is needed here.
                if (ShouldForceKick(now))
                    KickRender(strokeVisual, now);
                return;
            }

            var isMonitoring = RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled;
            var wasEmpty = PendingRedraws.Count == 0;
            PendingRedraws[strokeVisual] = new PendingRedraw
            {
                Kind = requestKind,
                // 始终记录 RequestedAt，用于 FPS/提交延迟 HUD 的提交延迟计算;
                // 调试日志采样走 isMonitoring 路径独立判断,这里不再依赖调试开关。
                RequestedAt = now,
                Gen0CollectionCountStart = isMonitoring ? GC.CollectionCount(0) : -1,
                Gen1CollectionCountStart = isMonitoring ? GC.CollectionCount(1) : -1,
                Gen2CollectionCountStart = isMonitoring ? GC.CollectionCount(2) : -1
            };

            if (wasEmpty || PendingEarliestRequestedAt == 0L || now < PendingEarliestRequestedAt)
            {
                PendingEarliestVisual = strokeVisual;
                PendingEarliestRequestedAt = now;
            }

            if (wasEmpty || ShouldForceKick(now))
            {
                // First dirty of a batch, or coalesce window expired / render stalled.
                KickRender(strokeVisual, now);
            }
            // Otherwise this request joins the already-subscribed rendering batch.
        }

        private static bool ShouldForceKick(long nowTicks)
        {
            if (!IsRenderingSubscribed || !FrameKickPending)
                return true;

            // No render observed yet after a kick — wait unless stalled.
            if (LastKickAt != 0L && (LastRenderingAt == 0L || LastRenderingAt < LastKickAt))
            {
                return nowTicks - LastKickAt >= StalledRenderKickTicks;
            }

            // Render has run since last kick: only force a new kick after coalesce window.
            if (LastKickAt != 0L)
                return nowTicks - LastKickAt >= CoalesceWindowTicks;

            return true;
        }

        private static void KickRender(StrokeVisual strokeVisual, long nowTicks)
        {
            EnsureRenderingSubscribed();
            EnsurePumpRunning(strokeVisual.Dispatcher);
            FrameKickPending = true;
            IdleEmptyFrameCount = 0;
            LastKickAt = nowTicks;
            strokeVisual.InvalidateVisual();
            if (RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled)
                BeginGlobalDispatcherProbe(strokeVisual.Dispatcher, nowTicks);
        }

        // CompositionTarget.Rendering 只在 WPF 真的出帧时回调。若某一帧的 Redraw 没有新点，
        // 没有制造真实脏区，渲染回调就再也不会来（Subscription 还在），墨迹会一直停住，
        // 直到抬笔 Flush 之类的外部脏区把它救回来。这里用一个与渲染事件解耦的定时泵，
        // 直接把待重绘批次画出来：AddVisual 本身就是真实脏区，会重新带动渲染。
        private static DispatcherTimer _inkPumpTimer;
        private static bool _inkPumpBusy;
        private const int InkPumpIntervalMs = 4;

        private static void EnsurePumpRunning(Dispatcher dispatcher)
        {
            if (dispatcher == null || _inkPumpTimer != null)
                return;

            _inkPumpTimer = new DispatcherTimer(
                TimeSpan.FromMilliseconds(InkPumpIntervalMs),
                DispatcherPriority.Render,
                PumpTick,
                dispatcher);
            _inkPumpTimer.Start();
        }

        private static void StopPump()
        {
            if (_inkPumpTimer == null)
                return;

            _inkPumpTimer.Stop();
            _inkPumpTimer = null;
        }

        private static void DrainPendingBatchNow()
        {
            if (_inkPumpBusy || PendingRedraws.Count == 0)
                return;

            _inkPumpBusy = true;
            try
            {
                var completedBatch = PendingRedraws;
                PendingRedraws = PendingSnapshot;
                PendingSnapshot = completedBatch;
                PendingRedraws.Clear();
                PendingEarliestVisual = null;
                PendingEarliestRequestedAt = 0L;

                foreach (var pair in PendingSnapshot)
                    ExecuteRedraw(pair.Key, pair.Value.Kind);

                PendingSnapshot.Clear();
                LastRenderingAt = Stopwatch.GetTimestamp();
                FrameKickPending = false;
            }
            finally
            {
                _inkPumpBusy = false;
            }
        }

        private static void PumpTick(object sender, EventArgs e)
        {
            if (_inkPumpBusy)
                return;

            if (PendingRedraws.Count == 0)
            {
                if (ActiveStrokeSessions == 0)
                    StopPump();
                return;
            }

            DrainPendingBatchNow();
        }

        private static void BeginGlobalDispatcherProbe(Dispatcher dispatcher, long startedAt)
        {
            if (dispatcher == null)
                return;

            // A pending probe already measures the dispatcher wait for this dirty batch.
            // Do not abort and enqueue another Render-priority operation for every re-kick:
            // that only churns the UI Dispatcher queue and can postpone the original probe.
            if (GlobalDispatcherProbeOperation?.Status == DispatcherOperationStatus.Pending)
                return;

            GlobalProbeStartedAt = startedAt;
            GlobalProbeDelayMs = 0;
            GlobalDispatcherProbeOperation = dispatcher.BeginInvoke(
                DispatcherPriority.Render,
                GlobalDispatcherProbeAction);
        }

        private static void CompleteGlobalDispatcherProbe()
        {
            var startedAt = GlobalProbeStartedAt;
            if (startedAt != 0L)
                GlobalProbeDelayMs = ToMilliseconds(Stopwatch.GetTimestamp() - startedAt);
        }

        private static void EnsureRenderingSubscribed()
        {
            if (IsRenderingSubscribed)
                return;

            CompositionTarget.Rendering += OnRendering;
            IsRenderingSubscribed = true;
        }

        private static void UnsubscribeIfIdle()
        {
            if (ActiveStrokeSessions != 0 || PendingRedraws.Count != 0 || !IsRenderingSubscribed)
                return;

            CompositionTarget.Rendering -= OnRendering;
            IsRenderingSubscribed = false;
            FrameKickPending = false;
            IdleEmptyFrameCount = 0;
        }

        private static void OnRendering(object sender, EventArgs e)
        {
            FrameKickPending = false;
            var renderedAt = Stopwatch.GetTimestamp();

            if (PendingRedraws.Count == 0)
            {
                IdleEmptyFrameCount++;
                if (ActiveStrokeSessions == 0 || IdleEmptyFrameCount >= IdleEmptyFrameUnbindThreshold)
                {
                    if (IsRenderingSubscribed)
                    {
                        CompositionTarget.Rendering -= OnRendering;
                        IsRenderingSubscribed = false;
                    }
                    IdleEmptyFrameCount = 0;
                }
                // 空闲帧也广播：让 HUD 知道当前是否有真实渲染在进行。
                RaiseRenderingSample(renderedAt, 0);
                return;
            }

            IdleEmptyFrameCount = 0;
            var renderingIntervalMs = LastRenderingAt != 0L
                ? ToMilliseconds(renderedAt - LastRenderingAt)
                : 0;
            if (renderingIntervalMs > 100)
                renderingIntervalMs = 0;
            LastRenderingAt = renderedAt;

            var probeDelayMs = GlobalProbeDelayMs;
            GlobalProbeDelayMs = 0;
            GlobalProbeStartedAt = 0;

            // Detach the current frame's batch in O(1). Any RequestRedraw raised while
            // executing this snapshot is added to the now-empty PendingRedraws dictionary
            // and therefore belongs to the next frame.
            var completedBatch = PendingRedraws;
            var completedEarliestVisual = PendingEarliestVisual;
            var completedEarliestRequestedAt = PendingEarliestRequestedAt;
            PendingRedraws = PendingSnapshot;
            PendingSnapshot = completedBatch;
            PendingRedraws.Clear();
            PendingEarliestVisual = null;
            PendingEarliestRequestedAt = 0L;

            double frameWaitSampleMs = 0;
            // The earliest dirty request was tracked on enqueue; avoid scanning the
            // entire batch solely to select its single FrameWait telemetry sample.
            if (completedEarliestVisual != null && completedEarliestRequestedAt != 0L
                && PendingSnapshot.TryGetValue(completedEarliestVisual, out var earliestRedraw))
            {
                var earliestPairKey = completedEarliestVisual;
                var earliestPairValue = earliestRedraw;
                frameWaitSampleMs = ToMilliseconds(renderedAt - completedEarliestRequestedAt);
                RealtimeInkPerformanceMonitor.RecordFrameWait(
                    earliestPairKey,
                    renderedAt - completedEarliestRequestedAt,
                    earliestPairValue.Gen0CollectionCountStart,
                    earliestPairValue.Gen1CollectionCountStart,
                    earliestPairValue.Gen2CollectionCountStart,
                    probeDelayMs,
                    renderingIntervalMs);
            }

            var frameWorkStart = Stopwatch.GetTimestamp();
            foreach (var pair in PendingSnapshot)
                ExecuteRedraw(pair.Key, pair.Value.Kind);
            var frameWorkMs = ToMilliseconds(Stopwatch.GetTimestamp() - frameWorkStart);

            // 诊断：按秒聚合帧率与自绘耗时。单帧 60ms 可能只是空闲间隙，
            // 「一秒内多少帧」才能区分「持续低帧率」和「偶发卡顿」。
            AccumulateFrameDiagnostics(renderingIntervalMs, frameWorkMs);

            // 保留原有事件广播供其他模块使用
            RaiseRenderingSample(renderedAt, frameWaitSampleMs);

            PendingSnapshot.Clear();

            if (PendingRedraws.Count > 0)
            {
                // Dirty arrived during redraw — schedule next frame once.
                EnsureRenderingSubscribed();
                FrameKickPending = true;
                LastKickAt = renderedAt;
                foreach (var pair in PendingRedraws)
                {
                    pair.Key.InvalidateVisual();
                    break;
                }
            }
            else if (ActiveStrokeSessions == 0)
            {
                UnsubscribeIfIdle();
            }
            else
            {
                // Keep a short warm window while strokes are active.
                EnsureRenderingSubscribed();
            }
        }

        private static void RecalculatePendingEarliest()
        {
            PendingEarliestVisual = null;
            PendingEarliestRequestedAt = 0L;
            foreach (var pair in PendingRedraws)
            {
                if (pair.Value.RequestedAt == 0L
                    || (PendingEarliestRequestedAt != 0L && pair.Value.RequestedAt >= PendingEarliestRequestedAt))
                    continue;

                PendingEarliestVisual = pair.Key;
                PendingEarliestRequestedAt = pair.Value.RequestedAt;
            }
        }

        private static double ToMilliseconds(long elapsedTicks)
        {
            return elapsedTicks * 1000.0 / Stopwatch.Frequency;
        }

        private static void ExecuteRedraw(StrokeVisual strokeVisual, RedrawRequestKind requestKind)
        {
            try
            {
                if (requestKind == RedrawRequestKind.Force)
                    strokeVisual.ForceRedraw();
                else
                    strokeVisual.Redraw();
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }
        }

        private static void RaiseRenderingSample(long renderedAtTicks, double frameWaitMs)
        {
            var handler = RenderingSampleAvailable;
            if (handler == null) return;
            try
            {
                handler.Invoke(renderedAtTicks, frameWaitMs);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"RealtimeInkFrameScheduler.RenderingSampleAvailable subscriber threw: {ex.Message}");
            }
        }

    }
}
