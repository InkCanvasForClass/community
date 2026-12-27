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

        // ---- 曲率感知预测（对齐 TouchSuite.Ink.Core StrokeModeler.BuildPrediction） ----
        private const double MotionWindowSeconds = 0.09;
        private const int MotionWindowMax = 40;
        private const double PredictMinSpeed = 55.0;
        private const double PredictMaxSpeed = 125.0;
        private const double PredictMaxArc = 10.0;
        private const double PredictMinLead = 0.006;
        private const double PredictMaxLead = 0.014;
        private const double PredictStepDt = 1.0 / 600.0;
        private const double EmitSpacing = 2.5;
        private const double MaxTurnRate = 18.0;
        private const double PredictSmoothTau = 0.032;
        private const double OmegaDeadZone = 1.2;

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

        private readonly struct MotionSample
        {
            public MotionSample(double x, double y, double t)
            {
                X = x;
                Y = y;
                T = t;
            }

            public double X { get; }
            public double Y { get; }
            public double T { get; }
        }

        private readonly List<WobbleSample> _window = new List<WobbleSample>();
        private readonly Queue<MotionSample> _motion = new Queue<MotionSample>();
        private double _sumWx, _sumWy, _sumDur, _sumDist;

        private double _tipX, _tipY;           // 模型笔尖（弹簧端点）
        private double _velX, _velY;           // 笔尖速度 px/s（弹簧状态，不是输入速度）
        private double _anchorX, _anchorY;     // 上一次输入（wobble 平滑后）的位置
        private double _lastInputT;            // 上一次输入的时间
        private double _lastMotionT;           // 运动学窗口里最后一个采样的时间
        private double _inputInterval = 1.0 / 120.0;   // 采样间隔的指数平均
        private double _rawX, _rawY;                    // 最后一个原始采样位置（收尾要追到它）
        private double _lastPredictDir = double.NaN;
        private double _pSpeed, _pDirSin, _pDirCos, _pOmega, _pLag, _pConf;
        private double _pLastT;
        private bool _pInit, _pLagInit, _pConfInit;

        public long LastInputTimestamp { get; private set; }
        public bool HasVelocity { get; private set; }
        public bool HasRawPoint => _window.Count > 0;
        public Point LastRawPoint => new Point(_rawX, _rawY);

        public void Reset(double x, double y) => Reset(x, y, 0);

        /// <summary>
        /// 用 <paramref name="ticks"/>（QPC，输入线程收到报文的时刻）作为起点时间；
        /// 传 0 则退回当前 QPC。必须是真实到达时间，不能用 UI 线程处理时间——
        /// 批量 drain 会把多条报文的时间拍平。
        /// </summary>
        public void Reset(double x, double y, long ticks)
        {
            _window.Clear();
            _motion.Clear();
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
            _lastMotionT = t;
            _inputInterval = 1.0 / 120.0;
            _lastPredictDir = double.NaN;
            _pInit = _pLagInit = _pConfInit = false;
            HasVelocity = false;
            LastInputTimestamp = ticks > 0 ? ticks : Stopwatch.GetTimestamp();

            _window.Add(new WobbleSample { X = x, Y = y, T = t });
            PushMotion(x, y, t);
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
            double motionT = t > _lastMotionT ? t : _lastMotionT + 0.0005;
            PushMotion(x, y, motionT);
            LastInputTimestamp = ticks > 0 ? ticks : Stopwatch.GetTimestamp();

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
            HasVelocity = _motion.Count >= 3 && (_lastMotionT - _motion.Peek().T) >= 0.012;
            if (!HasVelocity)
                _lastPredictDir = double.NaN;
            return added;
        }

        /// <summary>
        /// 实时预测延伸段（不写进提交笔画，只在视觉层追上手指并抵消 1 帧合成延迟）。
        /// </summary>
        public int BuildPrediction(double ageSeconds, List<Point> output)
        {
            output.Clear();
            if (!HasVelocity) return 0;
            if (!TryGetSmoothedMotion(out double speed, out double omega, out double dirRad)) return 0;
            if (speed < PredictMinSpeed) return 0;

            double speedConf = Clamp01((speed - PredictMinSpeed) / (PredictMaxSpeed - PredictMinSpeed));

            double omegaMag = Math.Abs(omega);
            if (omegaMag < OmegaDeadZone)
            {
                omega = 0;
            }
            else
            {
                double ramp = SmoothStep01((omegaMag - OmegaDeadZone) / OmegaDeadZone);
                omega = Math.Sign(omega) * (omegaMag - OmegaDeadZone) * ramp;
            }

            omega = Math.Clamp(omega, -MaxTurnRate, MaxTurnRate);
            double turnConf = 1.0 - SmoothStep01((Math.Abs(omega) - 6.0) / 14.0);

            double reverseConf = 1.0;
            if (!double.IsNaN(_lastPredictDir))
            {
                double diff = Math.Abs(NormalizeAngle(dirRad - _lastPredictDir));
                if (diff > 100.0 * Math.PI / 180.0)
                    reverseConf = 0.35;
                else if (diff > 55.0 * Math.PI / 180.0)
                    reverseConf = 0.75;
            }
            _lastPredictDir = dirRad;

            double conf = speedConf * turnConf * reverseConf;
            if (conf <= 0.02) return 0;

            _pConf = _pConfInit ? _pConf + (conf - _pConf) * 0.3 : conf;
            _pConfInit = true;
            conf = _pConf;

            double stale = Math.Max(0.0, ageSeconds - _inputInterval * 1.2);
            // 预测只补偿「平滑 + 合成」的固定延迟，不再按输入间隔放大。
            double nominalLead = Math.Clamp(_inputInterval * 1.2, PredictMinLead, PredictMaxLead);
            double remain = nominalLead - stale;
            if (remain <= 0.002) return 0;
            double freshness = remain / nominalLead;
            double lead = remain * conf;

            double lagX = _rawX - _tipX, lagY = _rawY - _tipY;
            double lagNow = Math.Sqrt(lagX * lagX + lagY * lagY);
            _pLag = _pLagInit ? _pLag + (lagNow - _pLag) * 0.25 : lagNow;
            _pLagInit = true;
            // 平滑器滞后不再全额补进去（那是甩尾的主要来源），只留很小一部分接住笔尾。
            double lagBudget = Math.Min(_pLag, 3.0) * 0.5 * freshness;
            double target = speed * lead + lagBudget;
            if (target < 1.0) return 0;
            target = Math.Min(target, PredictMaxArc);

            double px = _tipX, py = _tipY;
            output.Add(new Point(px, py));
            double travelled = 0.0, ang = 0.0;
            double nextEmit = EmitSpacing;
            int guard = 0;

            while (travelled < target && guard++ < 500)
            {
                ang += omega * PredictStepDt;
                double dir = dirRad + ang;
                px += Math.Cos(dir) * speed * PredictStepDt;
                py += Math.Sin(dir) * speed * PredictStepDt;
                travelled += speed * PredictStepDt;

                if (travelled + 1e-6 >= nextEmit)
                {
                    output.Add(new Point(px, py));
                    nextEmit += EmitSpacing;
                }
            }

            if (travelled > 0 && (output.Count == 1 || travelled - (nextEmit - EmitSpacing) > 0.4))
                output.Add(new Point(px, py));

            return output.Count;
        }

        private bool TryGetSmoothedMotion(out double speed, out double omega, out double dirRad)
        {
            if (!FitMotion(out double rawSpeed, out double rawDir, out double rawOmega, out double tEnd))
            {
                speed = omega = dirRad = 0;
                return false;
            }

            double rawSin = Math.Sin(rawDir);
            double rawCos = Math.Cos(rawDir);
            if (!_pInit)
            {
                _pSpeed = rawSpeed;
                _pDirSin = rawSin;
                _pDirCos = rawCos;
                _pOmega = rawOmega;
                _pLastT = tEnd;
                _pInit = true;
            }
            else
            {
                double dt = tEnd - _pLastT;
                if (dt > 0)
                {
                    double alpha = 1.0 - Math.Exp(-dt / PredictSmoothTau);
                    _pSpeed += (rawSpeed - _pSpeed) * alpha;
                    _pDirSin += (rawSin - _pDirSin) * alpha;
                    _pDirCos += (rawCos - _pDirCos) * alpha;
                    _pOmega += (rawOmega - _pOmega) * alpha;
                    _pLastT = tEnd;
                }
            }

            double dirLen = Math.Sqrt(_pDirSin * _pDirSin + _pDirCos * _pDirCos);
            if (dirLen < 1e-6)
            {
                dirRad = rawDir;
                _pDirSin = rawSin;
                _pDirCos = rawCos;
            }
            else
            {
                dirRad = Math.Atan2(_pDirSin, _pDirCos);
            }

            speed = _pSpeed;
            omega = _pOmega;
            return true;
        }

        private bool FitMotion(out double speed, out double dirRad, out double omega, out double tEnd)
        {
            speed = dirRad = omega = tEnd = 0;
            int n = _motion.Count;
            if (n < 3) return false;

            tEnd = _lastMotionT;
            double minDt = tEnd - _motion.Peek().T;
            if (minDt < 0.008) return false;

            const double halfLife = 0.032;
            double sw = 0, st = 0, st2 = 0, st3 = 0, st4 = 0;
            double sx = 0, stx = 0, st2x = 0;
            double sy = 0, sty = 0, st2y = 0;

            foreach (var p in _motion)
            {
                double u = p.T - tEnd;
                double w = Math.Exp(u / halfLife);
                double u2 = u * u;
                double u3 = u2 * u;
                double u4 = u2 * u2;
                sw += w;
                st += w * u;
                st2 += w * u2;
                st3 += w * u3;
                st4 += w * u4;
                sx += w * p.X;
                stx += w * u * p.X;
                st2x += w * u2 * p.X;
                sy += w * p.Y;
                sty += w * u * p.Y;
                st2y += w * u2 * p.Y;
            }

            double vx, vy, ax, ay;
            if (n >= 4 && Solve3(sw, st, st2, st, st2, st3, st2, st3, st4, sx, stx, st2x, out _, out vx, out double c2x)
                && Solve3(sw, st, st2, st, st2, st3, st2, st3, st4, sy, sty, st2y, out _, out vy, out double c2y))
            {
                ax = 2.0 * c2x;
                ay = 2.0 * c2y;
            }
            else if (Solve2(sw, st, st, st2, sx, stx, out _, out vx)
                && Solve2(sw, st, st, st2, sy, sty, out _, out vy))
            {
                ax = 0;
                ay = 0;
            }
            else
            {
                return false;
            }

            speed = Math.Sqrt(vx * vx + vy * vy);
            if (speed < 1e-3) return false;

            dirRad = Math.Atan2(vy, vx);
            omega = (vx * ay - vy * ax) / (speed * speed);
            return true;
        }

        private static bool Solve2(double a11, double a12, double a21, double a22,
            double b1, double b2, out double x0, out double x1)
        {
            x0 = x1 = 0;
            double det = a11 * a22 - a12 * a21;
            if (Math.Abs(det) < 1e-10) return false;
            x0 = (b1 * a22 - b2 * a12) / det;
            x1 = (a11 * b2 - a21 * b1) / det;
            return true;
        }

        private static bool Solve3(double a11, double a12, double a13,
            double a21, double a22, double a23,
            double a31, double a32, double a33,
            double b1, double b2, double b3,
            out double c0, out double c1, out double c2)
        {
            c0 = c1 = c2 = 0;
            double det = a11 * (a22 * a33 - a23 * a32)
                       - a12 * (a21 * a33 - a23 * a31)
                       + a13 * (a21 * a32 - a22 * a31);
            if (Math.Abs(det) < 1e-10) return false;

            c0 = (b1 * (a22 * a33 - a23 * a32) - a12 * (b2 * a33 - a23 * b3) + a13 * (b2 * a32 - a22 * b3)) / det;
            c1 = (a11 * (b2 * a33 - a23 * b3) - b1 * (a21 * a33 - a23 * a31) + a13 * (a21 * b3 - b2 * a31)) / det;
            c2 = (a11 * (a22 * b3 - b2 * a32) - a12 * (a21 * b3 - b2 * a31) + b1 * (a21 * a32 - a22 * a31)) / det;
            return true;
        }

        private void PushMotion(double x, double y, double t)
        {
            _motion.Enqueue(new MotionSample(x, y, t));
            _lastMotionT = t;
            double cutoff = t - MotionWindowSeconds;
            while (_motion.Count > 2 && (_motion.Count > MotionWindowMax || _motion.Peek().T < cutoff))
                _motion.Dequeue();
        }

        private static double NormalizeAngle(double a)
        {
            while (a > Math.PI) a -= 2.0 * Math.PI;
            while (a < -Math.PI) a += 2.0 * Math.PI;
            return a;
        }

        private static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;

        private static double SmoothStep01(double t)
        {
            t = Clamp01(t);
            return t * t * (3.0 - 2.0 * t);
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
