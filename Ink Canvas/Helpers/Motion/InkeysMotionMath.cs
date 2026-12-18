using System;

namespace Ink_Canvas.Helpers.Motion
{
    /// <summary>
    /// 移植自 Inkeys（<c>UI3.Animation.cppm</c>）的缓动曲线枚举。
    /// 曲线仅将线性时间进度映射为数值进度，不改变统一批次的结束时刻。
    /// </summary>
    internal enum InkeysCurve
    {
        Linear = 0,
        EaseInSine,
        EaseOutSine,
        EaseInOutSine,
        EaseInCubic,
        EaseOutCubic,
        EaseInOutCubic,
        EaseInBack,
        EaseOutBack,
        EaseInOutBack
    }

    /// <summary>
    /// 一段动画的曲线规格：支持单段曲线、两段关键帧曲线以及批次中途加入时的相位续接。
    /// </summary>
    internal readonly struct InkeysCurveSpec
    {
        public InkeysCurve First { get; }
        public InkeysCurve Second { get; }
        public double TimelineStartProgress { get; }
        public bool ContinueTimelinePhase { get; }

        public InkeysCurveSpec(
            InkeysCurve first,
            InkeysCurve second,
            double timelineStartProgress = 0.0,
            bool continueTimelinePhase = false)
        {
            First = first;
            Second = second;
            TimelineStartProgress = InkeysCurveMath.Clamp01(timelineStartProgress);
            ContinueTimelinePhase = continueTimelinePhase;
        }

        public static InkeysCurveSpec Single(InkeysCurve curve)
            => new InkeysCurveSpec(curve, curve, 0.0, false);
    }

    /// <summary>
    /// Inkeys 曲线数学与包络极值预测（无 WPF 依赖，可供单元测试直接验证）。
    /// 对齐 <c>UI3.Animation.cppm</c> 与 <c>Bar.WindowGeometry.cppm</c>。
    /// </summary>
    internal static class InkeysCurveMath
    {
        /// <summary>克制的 UI 回弹强度（与 Inkeys UI3.Animation.cppm 的 back = 1.1 一致）。</summary>
        public const double BackCoefficient = 1.1;

        private const double Epsilon = 1e-6;

        public static double Clamp01(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return 0.0;
            if (value <= 0.0) return 0.0;
            if (value >= 1.0) return 1.0;
            return value;
        }

        public static bool IsBackCurve(InkeysCurve curve)
            => curve == InkeysCurve.EaseInBack
               || curve == InkeysCurve.EaseOutBack
               || curve == InkeysCurve.EaseInOutBack;

        /// <summary>计算曲线在整个 [0, 1] 进度区间内的最小值与最大值（含 Back 过冲）。</summary>
        public static (double Minimum, double Maximum) GetExtrema(InkeysCurve curve)
        {
            static double EaseInMinimum(double c)
            {
                double p = 2.0 * c / (3.0 * (c + 1.0));
                return (c + 1.0) * p * p * p - c * p * p;
            }

            switch (curve)
            {
                case InkeysCurve.EaseInBack:
                    return (EaseInMinimum(BackCoefficient), 1.0);
                case InkeysCurve.EaseOutBack:
                    return (0.0, 1.0 - EaseInMinimum(BackCoefficient));
                case InkeysCurve.EaseInOutBack:
                {
                    double min = EaseInMinimum(BackCoefficient * 1.525) / 2.0;
                    return (min, 1.0 - min);
                }
                default:
                    return (0.0, 1.0);
            }
        }

        /// <summary>按 Inkeys 公式将线性进度映射为曲线权重。</summary>
        public static double Apply(InkeysCurve curve, double progress)
        {
            progress = Clamp01(progress);
            switch (curve)
            {
                case InkeysCurve.EaseInSine:
                    return 1.0 - Math.Cos(progress * Math.PI / 2.0);
                case InkeysCurve.EaseOutSine:
                    return Math.Sin(progress * Math.PI / 2.0);
                case InkeysCurve.EaseInOutSine:
                    return -(Math.Cos(Math.PI * progress) - 1.0) / 2.0;
                case InkeysCurve.EaseInCubic:
                    return progress * progress * progress;
                case InkeysCurve.EaseOutCubic:
                {
                    double inv = 1.0 - progress;
                    return 1.0 - inv * inv * inv;
                }
                case InkeysCurve.EaseInOutCubic:
                {
                    if (progress < 0.5) return 4.0 * progress * progress * progress;
                    double inv = -2.0 * progress + 2.0;
                    return 1.0 - inv * inv * inv / 2.0;
                }
                case InkeysCurve.EaseInBack:
                    return (BackCoefficient + 1.0) * progress * progress * progress
                           - BackCoefficient * progress * progress;
                case InkeysCurve.EaseOutBack:
                {
                    double s = progress - 1.0;
                    double s2 = s * s;
                    return 1.0 + (BackCoefficient + 1.0) * s2 * s + BackCoefficient * s2;
                }
                case InkeysCurve.EaseInOutBack:
                {
                    double c2 = BackCoefficient * 1.525;
                    double d = progress < 0.5 ? 2.0 * progress : 2.0 * progress - 2.0;
                    double d2 = d * d;
                    return progress < 0.5
                        ? d2 * ((c2 + 1.0) * d - c2) / 2.0
                        : (d2 * ((c2 + 1.0) * d + c2) + 2.0) / 2.0;
                }
                case InkeysCurve.Linear:
                default:
                    return progress;
            }
        }

        /// <summary>
        /// 从曲线中途续接时，单调曲线截取并归一化尾段；Back 曲线重建剩余段，避免非单调除法。
        /// 对齐 Inkeys <c>UiApplyCurveRange</c>。
        /// </summary>
        public static double ApplyRange(InkeysCurve curve, double startProgress, double progress)
        {
            startProgress = Clamp01(startProgress);
            progress = Math.Max(startProgress, Clamp01(progress));
            double localProgress = 1.0 - startProgress <= Epsilon
                ? 1.0
                : (progress - startProgress) / (1.0 - startProgress);
            if (IsBackCurve(curve)) return Apply(curve, localProgress);

            double startValue = Apply(curve, startProgress);
            double endValue = Apply(curve, 1.0);
            double denom = endValue - startValue;
            if (!double.IsFinite(denom) || Math.Abs(denom) <= Epsilon)
                return Apply(curve, localProgress);
            return (Apply(curve, progress) - startValue) / denom;
        }

        /// <summary>预测单段曲线覆盖的标量极值区间（含过冲）。对齐 <c>ResolveBarWindowSegmentRange</c>。</summary>
        public static (double Minimum, double Maximum) ResolveSegmentRange(
            double start, double target, double curveMin, double curveMax)
        {
            if (!double.IsFinite(start) || !double.IsFinite(target)) return (0.0, 0.0);
            if (!double.IsFinite(curveMin) || !double.IsFinite(curveMax))
            {
                curveMin = 0.0;
                curveMax = 1.0;
            }
            if (curveMin > curveMax) (curveMin, curveMax) = (curveMax, curveMin);
            double delta = target - start;
            double first = start + delta * curveMin;
            double second = start + delta * curveMax;
            return (Math.Min(first, second), Math.Max(first, second));
        }

        /// <summary>预测含可选中点关键帧的完整动画包络区间。对齐 <c>ResolveBarWindowAnimationRange</c>。</summary>
        public static (double Minimum, double Maximum) ResolveAnimationRange(
            double current, double start, double target,
            bool hasMiddle, double middle,
            InkeysCurve firstCurve, InkeysCurve secondCurve)
        {
            if (!double.IsFinite(current)) return (0.0, 0.0);
            double min = current;
            double max = current;
            if (Math.Abs(current - target) <= Epsilon && !hasMiddle) return (min, max);

            void AddSegment(double segStart, double segTarget, InkeysCurve curve)
            {
                var (cMin, cMax) = GetExtrema(curve);
                var (sMin, sMax) = ResolveSegmentRange(segStart, segTarget, cMin, cMax);
                if (sMin < min) min = sMin;
                if (sMax > max) max = sMax;
            }

            if (hasMiddle)
            {
                AddSegment(start, middle, firstCurve);
                AddSegment(middle, target, secondCurve);
            }
            else
            {
                AddSegment(start, target, firstCurve);
            }

            return (min, max);
        }
    }

    /// <summary>
    /// 统一动画批次时间轴（移植自 Inkeys <c>UiTimelineClass</c>）。
    /// 一组关联控件共用同一线性时间进度；前 50% 内加入的新变化复用剩余时长，后半程重开完整批次。
    /// </summary>
    internal sealed class InkeysBatchTimeline
    {
        public double Duration { get; private set; }
        public double Progress { get; private set; } = 1.0;

        public bool IsActive =>
            double.IsFinite(Duration) && Duration > 0.0
            && double.IsFinite(Progress) && Progress < 1.0;

        public void Restart(double durationSeconds)
        {
            Duration = double.IsFinite(durationSeconds) && durationSeconds > 0.0 ? durationSeconds : 0.0;
            Progress = Duration > 0.0 ? 0.0 : 1.0;
        }

        public void Advance(double dtSeconds, double speedRate)
        {
            if (!IsActive || !double.IsFinite(dtSeconds) || dtSeconds <= 0.0
                || !double.IsFinite(speedRate) || speedRate <= 0.0)
                return;

            Progress = InkeysCurveMath.Clamp01(Progress + dtSeconds * speedRate / Duration);
        }

        public double RemainingDuration => IsActive ? Duration * (1.0 - Progress) : 0.0;

        public bool CanJoin(double maxProgress = 0.5)
        {
            maxProgress = InkeysCurveMath.Clamp01(maxProgress);
            return IsActive && Progress <= maxProgress;
        }

        public void Settle()
        {
            Progress = 1.0;
        }
    }

    /// <summary>
    /// 单标量推进结果：供动画协调器判断本帧是否变化、是否仍在进行以及是否刚好到达关键帧中点。
    /// </summary>
    internal readonly struct InkeysScalarAdvanceResult
    {
        public bool Changed { get; }
        public bool Active { get; }
        public bool ReachedMidpoint { get; }

        public InkeysScalarAdvanceResult(bool changed, bool active, bool reachedMidpoint)
        {
            Changed = changed;
            Active = active;
            ReachedMidpoint = reachedMidpoint;
        }
    }

    /// <summary>
    /// 受时间驱动的动画标量（移植自 Inkeys <c>UiValueClass</c> / <c>UiPctClass</c>）。
    /// 每次重定向都从当前 <see cref="Val"/> 起步，保证任意时刻打断零跳变；支持 0.5 中点关键帧。
    /// </summary>
    internal sealed class InkeysAnimatedScalar
    {
        private const double Epsilon = 1e-6;

        private readonly bool _clampUnit;
        private bool _midpointTriggered;

        public double Val { get; private set; }
        public double Tar { get; private set; }
        public double StartV { get; private set; }
        public double MiddleV { get; private set; }
        public bool HasMiddle { get; private set; }
        public double Progress { get; private set; } = 1.0;
        public double Duration { get; private set; }
        public InkeysCurve DefaultCurve { get; set; }
        public InkeysCurve ActiveCurve { get; private set; }
        public InkeysCurve ActiveMiddleCurve { get; private set; }
        public double TimelineStartProgress { get; private set; }
        public bool ContinueTimelinePhase { get; private set; }

        public InkeysAnimatedScalar(double initialValue, InkeysCurve defaultCurve = InkeysCurve.EaseInOutCubic, bool clampUnit = false)
        {
            _clampUnit = clampUnit;
            DefaultCurve = defaultCurve;
            SetDirect(initialValue);
        }

        public bool IsSame => !HasMiddle && Math.Abs(Val - Tar) <= Epsilon && Progress >= 1.0 - Epsilon;

        public bool IsActive => !IsSame;

        public void SetDirect(double value)
        {
            if (!double.IsFinite(value)) value = 0.0;
            if (_clampUnit) value = InkeysCurveMath.Clamp01(value);

            Val = value;
            Tar = value;
            StartV = value;
            MiddleV = value;
            HasMiddle = false;
            _midpointTriggered = false;
            Progress = 1.0;
            Duration = 0.0;
            ActiveCurve = DefaultCurve;
            ActiveMiddleCurve = DefaultCurve;
            TimelineStartProgress = 0.0;
            ContinueTimelinePhase = false;
        }

        public bool SetTarget(
            double target,
            double durationSeconds,
            double? middle = null,
            bool forceRestart = false,
            InkeysCurveSpec? curveSpec = null)
        {
            if (!double.IsFinite(target)) return false;
            if (middle.HasValue && !double.IsFinite(middle.Value)) return false;

            if (_clampUnit)
            {
                target = InkeysCurveMath.Clamp01(target);
                if (middle.HasValue) middle = InkeysCurveMath.Clamp01(middle.Value);
            }

            if (!forceRestart && Math.Abs(Tar - target) <= Epsilon)
            {
                if (!middle.HasValue && !HasMiddle) return false;
                if (middle.HasValue && HasMiddle && Math.Abs(MiddleV - middle.Value) <= Epsilon) return false;
            }

            var spec = curveSpec ?? InkeysCurveSpec.Single(DefaultCurve);
            StartV = Val;
            Tar = target;
            Progress = 0.0;
            HasMiddle = middle.HasValue;
            MiddleV = middle ?? target;
            _midpointTriggered = false;

            ActiveCurve = spec.First;
            ActiveMiddleCurve = spec.Second;
            TimelineStartProgress = spec.TimelineStartProgress;
            ContinueTimelinePhase = spec.ContinueTimelinePhase;

            if (HasMiddle && ContinueTimelinePhase && TimelineStartProgress >= 0.5)
            {
                HasMiddle = false;
                ActiveCurve = ActiveMiddleCurve;
                TimelineStartProgress = InkeysCurveMath.Clamp01((TimelineStartProgress - 0.5) * 2.0);
            }

            Duration = double.IsFinite(durationSeconds) && durationSeconds > 0.0 ? durationSeconds : 0.0;
            if (Duration <= 0.0)
            {
                Val = Tar;
                Progress = 1.0;
                HasMiddle = false;
            }
            else if (!HasMiddle && Math.Abs(StartV - Tar) <= Epsilon)
            {
                Val = Tar;
                Progress = 1.0;
            }

            return true;
        }

        /// <summary>平移曲线原点（当布局参考基准平移时保持当前视觉位置与动画进度不变）。</summary>
        public void ShiftOrigin(double delta)
        {
            if (!double.IsFinite(delta) || Math.Abs(delta) <= Epsilon) return;
            Val += delta;
            Tar += delta;
            StartV += delta;
            MiddleV += delta;
        }

        public InkeysScalarAdvanceResult Advance(double dtSeconds, double speedRate, bool animationEnabled)
        {
            if (IsSame) return new InkeysScalarAdvanceResult(false, false, false);

            double before = Val;
            if (!animationEnabled || !double.IsFinite(Duration) || Duration <= 0.0)
            {
                bool firedMid = HasMiddle && !_midpointTriggered;
                Val = Tar;
                Progress = 1.0;
                HasMiddle = false;
                _midpointTriggered = true;
                return new InkeysScalarAdvanceResult(Math.Abs(Val - before) > Epsilon || firedMid, false, firedMid);
            }

            if (!double.IsFinite(dtSeconds) || dtSeconds <= 0.0
                || !double.IsFinite(speedRate) || speedRate <= 0.0)
            {
                return new InkeysScalarAdvanceResult(false, true, false);
            }

            double nextProgress = InkeysCurveMath.Clamp01(Progress + dtSeconds * speedRate / Duration);
            bool reachedMidpoint = false;

            if (HasMiddle)
            {
                if (!_midpointTriggered && nextProgress >= 0.5)
                {
                    // 跨越中点的那一帧精确落在关键帧值（对齐 Inkeys UiKeyframeTimelineClass），
                    // 让换边重排在完全收拢、全透明的瞬间原子完成。
                    _midpointTriggered = true;
                    reachedMidpoint = true;
                    Val = MiddleV;
                    Progress = nextProgress;
                }
                else if (nextProgress < 0.5)
                {
                    Progress = nextProgress;
                    double local = InkeysCurveMath.Clamp01(nextProgress * 2.0);
                    double weight = EvaluateSegmentWeight(ActiveCurve, local);
                    Val = StartV + (MiddleV - StartV) * weight;
                }
                else
                {
                    Progress = nextProgress;
                    double local = InkeysCurveMath.Clamp01((nextProgress - 0.5) * 2.0);
                    double weight = EvaluateSegmentWeight(ActiveMiddleCurve, local);
                    Val = MiddleV + (Tar - MiddleV) * weight;
                }

                if (Progress >= 1.0 - Epsilon && !reachedMidpoint)
                {
                    Val = Tar;
                    Progress = 1.0;
                    HasMiddle = false;
                }
            }
            else
            {
                Progress = nextProgress;
                if (Progress >= 1.0 - Epsilon)
                {
                    Val = Tar;
                    Progress = 1.0;
                }
                else
                {
                    double weight = EvaluateSegmentWeight(ActiveCurve, Progress);
                    Val = StartV + (Tar - StartV) * weight;
                }
            }

            if (_clampUnit) Val = InkeysCurveMath.Clamp01(Val);

            bool changed = Math.Abs(Val - before) > Epsilon || reachedMidpoint;
            return new InkeysScalarAdvanceResult(changed, !IsSame, reachedMidpoint);
        }

        private double EvaluateSegmentWeight(InkeysCurve curve, double localProgress)
        {
            if (ContinueTimelinePhase && TimelineStartProgress > 0.0)
            {
                double mapped = TimelineStartProgress + (1.0 - TimelineStartProgress) * localProgress;
                return InkeysCurveMath.ApplyRange(curve, TimelineStartProgress, mapped);
            }
            return InkeysCurveMath.Apply(curve, localProgress);
        }

        public (double Minimum, double Maximum) PredictRange()
            => InkeysCurveMath.ResolveAnimationRange(
                Val, StartV, Tar, HasMiddle, MiddleV, ActiveCurve, ActiveMiddleCurve);
    }

    /// <summary>
    /// 主栏批次曲线决策（移植自 Inkeys <c>Bar.MainContent.cpp:ResolveMainBarBatch</c>）。
    /// </summary>
    internal readonly struct InkeysBatchDecision
    {
        public bool Restarted { get; }
        public bool ForceRestart { get; }
        public double Duration { get; }
        public InkeysCurveSpec ValueCurve { get; }
        public InkeysCurveSpec OpacityCurve { get; }

        public InkeysBatchDecision(
            bool restarted,
            bool forceRestart,
            double duration,
            InkeysCurveSpec valueCurve,
            InkeysCurveSpec opacityCurve)
        {
            Restarted = restarted;
            ForceRestart = forceRestart;
            Duration = duration;
            ValueCurve = valueCurve;
            OpacityCurve = opacityCurve;
        }
    }

    internal sealed class InkeysBatchController
    {
        public const double DefaultOperationDurationSeconds = 0.40;

        public InkeysBatchTimeline Timeline { get; } = new InkeysBatchTimeline();
        private InkeysCurve _activeCurve = InkeysCurve.EaseOutCubic;

        public InkeysBatchDecision Resolve(
            bool fold,
            bool foldChanged,
            bool layoutChanged,
            bool layoutExpands,
            bool sideSwitch,
            double baseDuration = DefaultOperationDurationSeconds)
        {
            bool lateLayoutChange = !fold && Timeline.IsActive && layoutChanged && !Timeline.CanJoin(0.5);
            bool forceRestart = foldChanged || sideSwitch || lateLayoutChange;
            bool restart = foldChanged || sideSwitch || lateLayoutChange || (!fold && !Timeline.IsActive && layoutChanged);

            if (restart)
            {
                if (sideSwitch)
                {
                    _activeCurve = InkeysCurve.EaseInOutCubic;
                }
                else if (foldChanged)
                {
                    _activeCurve = fold ? InkeysCurve.EaseInBack : InkeysCurve.EaseOutBack;
                }
                else
                {
                    // 展开保留克制回弹活力；收起立即响应并在末端平稳减速到零，无回弹抖动。
                    _activeCurve = layoutExpands ? InkeysCurve.EaseOutBack : InkeysCurve.EaseOutCubic;
                }

                Timeline.Restart(baseDuration);
            }
            else if (Timeline.IsActive && layoutChanged)
            {
                _activeCurve = layoutExpands ? InkeysCurve.EaseOutBack : InkeysCurve.EaseOutCubic;
            }

            bool active = Timeline.IsActive;
            double duration = active ? Timeline.RemainingDuration : baseDuration;
            double phase = active ? Timeline.Progress : 0.0;
            bool continuePhase = active && phase > 0.0 && !sideSwitch;

            InkeysCurve valueCurve = active ? _activeCurve : InkeysCurve.EaseInOutCubic;
            InkeysCurve opacityCurve;
            if (sideSwitch)
            {
                opacityCurve = InkeysCurve.EaseOutSine;
            }
            else if (foldChanged)
            {
                opacityCurve = fold ? InkeysCurve.EaseInSine : InkeysCurve.EaseOutSine;
            }
            else if (layoutChanged)
            {
                opacityCurve = layoutExpands ? InkeysCurve.EaseOutSine : InkeysCurve.EaseOutCubic;
            }
            else
            {
                opacityCurve = _activeCurve == InkeysCurve.EaseInBack
                    ? InkeysCurve.EaseInSine
                    : InkeysCurve.EaseOutSine;
            }

            var valueSpec = sideSwitch
                ? new InkeysCurveSpec(InkeysCurve.EaseInCubic, InkeysCurve.EaseOutBack, 0.0, false)
                : new InkeysCurveSpec(valueCurve, valueCurve, phase, continuePhase);

            var opacitySpec = sideSwitch
                ? new InkeysCurveSpec(InkeysCurve.EaseOutSine, InkeysCurve.EaseOutSine, 0.0, false)
                : new InkeysCurveSpec(opacityCurve, opacityCurve, phase, continuePhase);

            return new InkeysBatchDecision(restart, forceRestart, duration, valueSpec, opacitySpec);
        }

        public void Settle()
        {
            Timeline.Settle();
        }
    }
}
