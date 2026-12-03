using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// 实时墨迹位置平滑模型：移植 TouchSuite.Ink.Core / Chromium ink_stroke_modeler 的核心三步
    /// （Inkeys 用的就是同一套算法）。
    ///
    /// <para>① <b>Wobble 平滑</b>：对原始采样做「按时间加权的滑动平均」，再按平均速度在
    /// 均值位置与原始位置之间插值——低速几乎全用均值（抑制数字板抖动），
    /// 快速书写时逼近原始位置（不拖泥带水）。</para>
    ///
    /// <para>② <b>弹簧-质量-阻尼</b>：笔尖不是直接跳到输入点，而是被弹簧拉着追输入、受阻尼减速——
    /// 顺滑但不飘：位置二阶连续，速度不会突变。</para>
    ///
    /// <para>③ <b>固定间隔重采样</b>：每次输入按 360Hz 拆成若干小步逐积分，输出间隔均匀的点。
    /// 渲染与输入采样率解耦，画出来的折线段足够短，看不出棱角。</para>
    ///
    /// <para>抬笔收尾（<see cref="Finish"/>）：目标固定在最后一次原始输入，继续弹簧积分追过去，
    /// 但只接受「离终点越来越近」的点，过冲立即停——尾段与前面笔迹同向连续，不会折出小勾；
    /// 真实抬手坐标本身不进几何。</para>
    ///
    /// <para>参数对齐 Inkeys Fps120 档（min_output_rate=360、wobble_timeout=2.5/120）。
    /// 单位：位置=屏幕物理像素，时间=秒。本移植只做位置平滑，
    /// 宽度/压感仍走应用自己的 DrawingAttributes 管线。</para>
    /// </summary>
    internal sealed class RealtimeStrokeModeler
    {
        private const double SpringMass = 11.0 / 32400.0;   // s²，弹簧质量的倒数（Chromium 默认）
        private const double Drag = 72.0;                   // 1/s，阻尼
        private const double MinOutputRate = 360.0;         // Hz，重采样输出率（Inkeys Fps120 档）
        private const double WobbleTimeout = 2.5 / 120.0;   // s，滑动平均窗口（Inkeys Fps120 档）
        private const double ExpectedSpeed = 500.0;         // px/s，期望书写速度
        private const double WobbleSpeedFloor = 0.015 * ExpectedSpeed;  // 7.5 px/s：以下全用均值
        private const double WobbleSpeedCeiling = 0.08 * ExpectedSpeed;  // 40 px/s：以上不用平滑
        private const int MaxStepsPerInput = 700;           // 单次输入最多拆多少步（防挂起后爆量）

        /// <summary>
        /// 输入间隔低于它（约 550Hz 以上）时把弹簧质量调小（跟得更紧），平滑不缺席：
        /// 1000Hz 鼠标绕圈要的是「少一点相位滞后」，不是「关掉平滑」。
        /// </summary>
        private const double DirectTrackInterval = 0.0018;

        /// <summary>提交笔画上打的标记：该笔已实时平滑，收笔后贝塞尔平滑不要再整笔替换它。</summary>
        public static readonly Guid RawRealtimeSmoothedGuid =
            new Guid("8E1F3A54-6C7B-4D2E-9F5A-C0D81B2E7A3C");

        private sealed class WobbleSample
        {
            public double X, Y, T;      // 原始位置与时间
            public double Wx, Wy;       // 位置 × 停留时长（加权和用）
            public double Dur;          // 距上一个采样的时长
            public double Dist;          // 距上一个采样的距离
        }

        private readonly List<WobbleSample> _window = new List<WobbleSample>();
        private double _sumWx, _sumWy, _sumDur, _sumDist;

        private double _tipX, _tipY;           // 模型笔尖（弹簧端点）
        private double _velX, _velY;           // 笔尖速度 px/s（弹簧状态，不是输入速度）
        private double _anchorX, _anchorY;     // 上一次输入（wobble 平滑后）的位置
        private double _lastInputT;            // 上一次输入的时间
        private double _inputInterval = 1.0 / 120.0;   // 采样间隔的指数平均
        private double _rawX, _rawY;                    // 最后一个原始采样位置（收尾要追到它）

        public void Reset(double x, double y) => Reset(x, y, 0);

        /// <summary>
        /// 用 <paramref name="ticks"/>（QPC，输入线程收到报文的时刻）作为起点时间；
        /// 传 0 则退回当前 QPC。必须是真实到达时间，不能用 UI 线程处理时间——
        /// 批量 drain 会把多条报文的时间拍平。
        /// </summary>
        public void Reset(double x, double y, long ticks)
        {
            _window.Clear();
            _sumWx = _sumWy = _sumDur = _sumDist = 0;

            double t = ResolveSeconds(ticks);
            _tipX = x;
            _tipY = y;
            _velX = _velY = 0;
            _anchorX = x;
            _anchorY = y;
            _rawX = x;
            _rawY = y;
            _lastInputT = t;
            _inputInterval = 1.0 / 120.0;

            _window.Add(new WobbleSample { X = x, Y = y, T = t });
        }

        /// <summary>
        /// 吃一个原始采样，把这段位移按固定输出率拆成若干步积分，平滑点追加到 <paramref name="output"/>。
        /// 返回新追加的点数；0 = 断流太久已重置（调用方补一个原始点即可）。
        /// </summary>
        public int Update(double x, double y, long ticks, List<Point> output)
        {
            double t = ResolveSeconds(ticks);
            double dt = t - _lastInputT;
            if (dt > 0.5)
            {
                // 中间断过（设备挂起/丢包）：直接用原始点重启模型，避免一次性补上千步
                Reset(x, y, ticks);
                return 0;
            }

            // dt<=0 是常态：一条 WM_INPUT 里的多帧、或者 UI 线程一次 drain 掉整批报文，
            // 都会让相邻报文的时间差归零。这里绝对不能直接落原始点——那等于跳过平滑，
            // 60Hz 鼠标画圆就退化成 60 边形。改用估计采样间隔继续积分。
            if (dt <= 0)
                dt = _inputInterval;

            // 采样间隔指数平均：高回报率设备自动切「跟得更紧」档
            _inputInterval += (Math.Clamp(dt, 1.0 / 1000.0, 0.05) - _inputInterval) * 0.2;

            (double ax, double ay) = Wobble(x, y, t);

            int steps = (int)Math.Ceiling(dt * MinOutputRate);
            steps = Math.Clamp(steps, 1, MaxStepsPerInput);

            double stepDt = dt / steps;
            double fromX = _anchorX, fromY = _anchorY;
            bool highRate = _inputInterval < DirectTrackInterval;
            // 1.0 = 原始质量；0.35 = 跟得最紧。仍然经过弹簧积分，抖动依旧被吸收。
            double springScale = highRate ? 0.35 : 1.0;

            int added = 0;
            for (int i = 1; i <= steps; i++)
            {
                double u = (double)i / steps;
                double anchorX = fromX + (ax - fromX) * u;   // 输入点之间线性插值当"锚点"
                double anchorY = fromY + (ay - fromY) * u;

                // 弹簧 + 阻尼积分（半隐式欧拉，与 Chromium 一致）
                double accX = (anchorX - _tipX) / (SpringMass * springScale) - Drag * _velX;
                double accY = (anchorY - _tipY) / (SpringMass * springScale) - Drag * _velY;
                _velX += accX * stepDt;
                _velY += accY * stepDt;
                _tipX += _velX * stepDt;
                _tipY += _velY * stepDt;

                output.Add(new Point(_tipX, _tipY));
                added++;
            }

            _anchorX = ax;
            _anchorY = ay;
            _lastInputT = t;
            _rawX = x;
            _rawY = y;
            return added;
        }

        /// <summary>
        /// 抬笔收尾：目标固定在最后一次原始输入（wobble 均值滞后半个窗口、弹簧再滞后十几像素，
        /// 不追的话笔画会短一截），继续用同一套弹簧积分追过去，但只接受「离终点越来越近」的点——
        /// 弹簧一旦开始回头（过冲）立即停。目标点本身不进几何，避免尾部多出一条直线小勾。
        /// </summary>
        public int Finish(List<Point> output)
        {
            double targetX = _rawX, targetY = _rawY;
            double dx = targetX - _tipX, dy = targetY - _tipY;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 0.5) return 0;

            double x = _tipX, y = _tipY, vx = _velX, vy = _velY;
            double prevDist = dist;
            double stepDt = 1.0 / MinOutputRate;
            int added = 0;
            const int maxSteps = 24;   // ≈67ms @360Hz：够追上常见滞后，又不会无限收敛

            for (int i = 0; i < maxSteps; i++)
            {
                double accX = (targetX - x) / SpringMass - Drag * vx;
                double accY = (targetY - y) / SpringMass - Drag * vy;
                vx += accX * stepDt;
                vy += accY * stepDt;
                double nx = x + vx * stepDt;
                double ny = y + vy * stepDt;

                double d = Math.Sqrt((targetX - nx) * (targetX - nx) + (targetY - ny) * (targetY - ny));
                if (!(d < prevDist - 0.01))
                    break;   // 开始过冲/回头：到此为止，不把回勾画出来

                output.Add(new Point(nx, ny));
                x = nx;
                y = ny;
                prevDist = d;
                added++;

                if (d < 0.05)
                    break;
            }

            _tipX = x;
            _tipY = y;
            _velX = _velY = 0;
            return added;
        }

        /// <summary>
        /// wobble 平滑：返回「按速度混合后的输入位置」。
        /// 均值按每段停留时长加权（而不是简单算术平均），所以手停住时不会漂。
        /// </summary>
        private (double X, double Y) Wobble(double x, double y, double t)
        {
            if (_window.Count == 0)
                return (x, y);

            WobbleSample last = _window[_window.Count - 1];
            double dur = t - last.T;
            double dist = Math.Sqrt((x - last.X) * (x - last.X) + (y - last.Y) * (y - last.Y));
            var sample = new WobbleSample
            {
                X = x,
                Y = y,
                T = t,
                Wx = x * dur,
                Wy = y * dur,
                Dur = dur,
                Dist = dist,
            };
            _window.Add(sample);
            _sumWx += sample.Wx;
            _sumWy += sample.Wy;
            _sumDur += dur;
            _sumDist += dist;

            while (_window.Count > 2 && _window[0].T < t - WobbleTimeout)
            {
                WobbleSample old = _window[0];
                _sumWx -= old.Wx;
                _sumWy -= old.Wy;
                _sumDur -= old.Dur;
                _sumDist -= old.Dist;
                _window.RemoveAt(0);
            }

            if (_sumDur <= 0)
                return (x, y);

            double avgX = _sumWx / _sumDur;
            double avgY = _sumWy / _sumDur;
            double avgSpeed = _sumDist / _sumDur;

            // 速度越低越信均值（更平滑），越快越贴原始位置（不拖）
            double k = (avgSpeed - WobbleSpeedFloor) / (WobbleSpeedCeiling - WobbleSpeedFloor);
            k = Math.Clamp(k, 0, 1);
            return (avgX + (x - avgX) * k, avgY + (y - avgY) * k);
        }

        private static double ResolveSeconds(long ticks) =>
            TicksToSeconds(ticks > 0 ? ticks : Stopwatch.GetTimestamp());

        private static double TicksToSeconds(long ticks) =>
            ticks <= 0 ? 0 : ticks / (double)Stopwatch.Frequency;
    }
}
