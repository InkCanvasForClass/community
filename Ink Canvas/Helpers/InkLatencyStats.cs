using System;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 墨水输入延迟分段统计，供右上角 HUD 直接显示：
    /// <list type="bullet">
    /// <item>入队：报文在输入线程被收下 → 主线程开始处理（含 UI 线程排队/渲染优先级等待）；</item>
    /// <item>处理：主线程处理一条报文（平滑、加点、投递绘制）；</item>
    /// <item>线程：投递墨水线程 → 墨水线程真正开始绘制（仅多线程墨迹生效时统计）；</item>
    /// <item>绘制：墨水线程画这一批线段的耗时（仅多线程墨迹生效时统计）。</item>
    /// </list>
    /// 上屏总延迟还要叠加最后一帧的合成/呈现时间，HUD 的帧率行已经给出帧间隔参考。
    /// </summary>
    internal static class InkLatencyStats
    {
        /// <summary>指数滑动平均系数：越小越平滑，越大越跟手。</summary>
        private const double EmaAlpha = 0.15;

        private static readonly object Sync = new object();
        private static double _queueEma;
        private static double _processEma;
        private static double _inkQueueEma;
        private static double _inkDrawEma;
        private static double _queueMax;
        private static double _processMax;
        private static double _inkQueueMax;
        private static double _inkDrawMax;
        private static long _windowStartTick;
        private static long _lastInkThreadReportTick;

        public static void ReportInputQueue(double ms)
            => Report(ref _queueEma, ref _queueMax, ms);

        public static void ReportProcessing(double ms)
            => Report(ref _processEma, ref _processMax, ms);

        public static void ReportInkThreadQueue(double ms)
        {
            _lastInkThreadReportTick = Environment.TickCount64;
            Report(ref _inkQueueEma, ref _inkQueueMax, ms);
        }

        public static void ReportInkThreadDraw(double ms)
        {
            _lastInkThreadReportTick = Environment.TickCount64;
            Report(ref _inkDrawEma, ref _inkDrawMax, ms);
        }

        /// <summary>把 QPC 时间差换算成毫秒。</summary>
        public static double TicksToMilliseconds(long ticks)
            => ticks <= 0 ? 0.0 : ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

        /// <summary>HUD 用的一行延迟摘要；没有近期墨水线程样本时只显示前两段。</summary>
        public static string Describe(bool includeInkThread)
        {
            lock (Sync)
            {
                RollWindow();
                // 鼠标笔画走主线程，多线程墨迹开启也不会有新样本；
                // 只有 2 秒内确实收到过墨水线程样本才显示线程/绘制两段，避免展示旧数据。
                bool showInkThread = includeInkThread
                    && _lastInkThreadReportTick != 0
                    && Environment.TickCount64 - _lastInkThreadReportTick <= 2000;
                string line = string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "延迟 入队 {0:F1} 处理 {1:F1}", _queueEma, _processEma);
                if (showInkThread)
                {
                    line += string.Format(System.Globalization.CultureInfo.InvariantCulture,
                        " 线程 {0:F1} 绘制 {1:F1}", _inkQueueEma, _inkDrawEma);
                }
                line += string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    " | 峰 {0:F0}/{1:F0}/{2:F0}/{3:F0} ms",
                    _queueMax, _processMax, _inkQueueMax, _inkDrawMax);
                return line;
            }
        }

        private static void Report(ref double ema, ref double max, double ms)
        {
            if (double.IsNaN(ms) || double.IsInfinity(ms) || ms < 0.0) return;
            lock (Sync)
            {
                RollWindow();
                ema = ema <= 0.0 ? ms : ema + (ms - ema) * EmaAlpha;
                if (ms > max) max = ms;
            }
        }

        /// <summary>峰值按秒清零，避免早期一次卡顿永久留在 HUD 上。</summary>
        private static void RollWindow()
        {
            long now = Environment.TickCount64;
            if (_windowStartTick == 0)
            {
                _windowStartTick = now;
                return;
            }
            if (now - _windowStartTick < 1000) return;

            _windowStartTick = now;
            _queueMax = 0;
            _processMax = 0;
            _inkQueueMax = 0;
            _inkDrawMax = 0;
        }
    }
}
