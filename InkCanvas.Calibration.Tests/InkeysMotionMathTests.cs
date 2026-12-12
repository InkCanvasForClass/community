using System;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Helpers.Motion;

namespace InkCanvas.Calibration.Tests
{
    /// <summary>
    /// 移植自 Inkeys（<c>UI3.Animation.cppm</c> / <c>Bar.WindowGeometry.cppm</c> / <c>Bar.MainContent.cpp</c>）
    /// 的曲线数学、包络预测、批次时间轴与关键帧标量行为测试。
    /// </summary>
    internal static class InkeysMotionMathTests
    {
        public static void RunAll()
        {
            Run(nameof(CurvesHitEndpointsExactly), CurvesHitEndpointsExactly);
            Run(nameof(BackExtremaMatchSampledCurve), BackExtremaMatchSampledCurve);
            Run(nameof(ApplyRangeContinuesMonotonicSmoothly), ApplyRangeContinuesMonotonicSmoothly);
            Run(nameof(AnimationRangeEnclosesOvershootAndMidpoint), AnimationRangeEnclosesOvershootAndMidpoint);
            Run(nameof(BatchTimelineJoinWindowAndSettle), BatchTimelineJoinWindowAndSettle);
            Run(nameof(AnimatedScalarMidpointLandsExactlyOnMiddle), AnimatedScalarMidpointLandsExactlyOnMiddle);
            Run(nameof(AnimatedScalarRetargetStartsFromCurrentValue), AnimatedScalarRetargetStartsFromCurrentValue);
            Run(nameof(BatchControllerSelectsInkeysCurves), BatchControllerSelectsInkeysCurves);
            Run(nameof(OpacityCurvesMatchInkeysFormulas), OpacityCurvesMatchInkeysFormulas);
            Run(nameof(EdgeGeometryAutoFlipBackBehavior), EdgeGeometryAutoFlipBackBehavior);
        }

        private static void CurvesHitEndpointsExactly()
        {
            foreach (InkeysCurve curve in Enum.GetValues(typeof(InkeysCurve)))
            {
                double start = InkeysCurveMath.Apply(curve, 0.0);
                double end = InkeysCurveMath.Apply(curve, 1.0);
                Check(Math.Abs(start) < 1e-6, $"{curve} at 0 was {start}");
                Check(Math.Abs(end - 1.0) < 1e-6, $"{curve} at 1 was {end}");
            }
        }

        private static void BackExtremaMatchSampledCurve()
        {
            foreach (var curve in new[] { InkeysCurve.EaseInBack, InkeysCurve.EaseOutBack, InkeysCurve.EaseInOutBack })
            {
                var (predMin, predMax) = InkeysCurveMath.GetExtrema(curve);
                double sampledMin = double.PositiveInfinity;
                double sampledMax = double.NegativeInfinity;
                for (int i = 0; i <= 1000; i++)
                {
                    double v = InkeysCurveMath.Apply(curve, i / 1000.0);
                    if (v < sampledMin) sampledMin = v;
                    if (v > sampledMax) sampledMax = v;
                }
                Check(Math.Abs(predMin - sampledMin) < 1e-3, $"{curve} min mismatch: pred={predMin:F5} sampled={sampledMin:F5}");
                Check(Math.Abs(predMax - sampledMax) < 1e-3, $"{curve} max mismatch: pred={predMax:F5} sampled={sampledMax:F5}");
            }

            // EaseOutBack(1.1) 过冲克制在 ~4.5% 左右
            var (_, outBackMax) = InkeysCurveMath.GetExtrema(InkeysCurve.EaseOutBack);
            Check(outBackMax > 1.03 && outBackMax < 1.08, $"EaseOutBack overshoot out of expected range: {outBackMax:F4}");
        }

        private static void ApplyRangeContinuesMonotonicSmoothly()
        {
            foreach (var curve in new[] { InkeysCurve.EaseOutCubic, InkeysCurve.EaseInOutCubic, InkeysCurve.EaseOutSine })
            {
                double atStart = InkeysCurveMath.ApplyRange(curve, 0.35, 0.35);
                double atMid = InkeysCurveMath.ApplyRange(curve, 0.35, 0.7);
                double atEnd = InkeysCurveMath.ApplyRange(curve, 0.35, 1.0);
                Check(Math.Abs(atStart) < 1e-6, $"{curve} ApplyRange start={atStart}");
                Check(atMid > 0.0 && atMid < 1.0, $"{curve} ApplyRange mid={atMid}");
                Check(Math.Abs(atEnd - 1.0) < 1e-6, $"{curve} ApplyRange end={atEnd}");
            }
        }

        private static void AnimationRangeEnclosesOvershootAndMidpoint()
        {
            var (min, max) = InkeysCurveMath.ResolveAnimationRange(
                current: 400, start: 400, target: 800,
                hasMiddle: true, middle: 0,
                firstCurve: InkeysCurve.EaseInCubic,
                secondCurve: InkeysCurve.EaseOutBack);

            Check(min <= 0.0 + 1e-6, $"midpoint 0 not covered: min={min}");
            Check(max > 820.0 && max < 860.0, $"EaseOutBack overshoot not covered: max={max}");
        }

        private static void BatchTimelineJoinWindowAndSettle()
        {
            var tl = new InkeysBatchTimeline();
            Check(!tl.IsActive, "new timeline must be idle");

            tl.Restart(0.40);
            Check(tl.IsActive && tl.CanJoin(0.5), "fresh timeline must allow join");

            tl.Advance(0.16, 1.0); // progress = 0.40
            Check(tl.CanJoin(0.5), "progress 0.40 should allow join");
            Check(Math.Abs(tl.RemainingDuration - 0.24) < 1e-5, $"remaining={tl.RemainingDuration}");

            tl.Advance(0.10, 1.0); // progress = 0.65
            Check(!tl.CanJoin(0.5), "progress 0.65 must reject join");

            tl.Advance(0.30, 1.0);
            Check(!tl.IsActive && Math.Abs(tl.Progress - 1.0) < 1e-6, "timeline must settle at 1.0");
        }

        private static void AnimatedScalarMidpointLandsExactlyOnMiddle()
        {
            var scalar = new InkeysAnimatedScalar(600.0);
            var spec = new InkeysCurveSpec(InkeysCurve.EaseInCubic, InkeysCurve.EaseOutBack);
            scalar.SetTarget(600.0, 0.40, middle: 0.0, forceRestart: true, curveSpec: spec);

            int midpointCount = 0;
            double valueAtMidpoint = double.NaN;
            double maxVal = 0.0;

            for (int frame = 0; frame < 40; frame++)
            {
                var res = scalar.Advance(1.0 / 60.0, 1.0, animationEnabled: true);
                if (res.ReachedMidpoint)
                {
                    midpointCount++;
                    valueAtMidpoint = scalar.Val;
                }
                if (scalar.Val > maxVal) maxVal = scalar.Val;
            }

            Check(midpointCount == 1, $"midpoint must trigger exactly once, got {midpointCount}");
            Check(Math.Abs(valueAtMidpoint) < 1e-6, $"value at midpoint must be exact 0, got {valueAtMidpoint}");
            Check(maxVal > 615.0, $"second half EaseOutBack must show subtle overshoot, got max={maxVal:F2}");
            Check(scalar.IsSame && Math.Abs(scalar.Val - 600.0) < 1e-6, $"final scalar={scalar.Val}");
        }

        private static void AnimatedScalarRetargetStartsFromCurrentValue()
        {
            var scalar = new InkeysAnimatedScalar(100.0);
            scalar.SetTarget(500.0, 0.40);
            for (int i = 0; i < 8; i++) scalar.Advance(1.0 / 60.0, 1.0, true);

            double beforeRetarget = scalar.Val;
            Check(beforeRetarget > 120.0 && beforeRetarget < 480.0, $"mid value={beforeRetarget}");

            scalar.SetTarget(100.0, 0.40, forceRestart: true);
            Check(Math.Abs(scalar.Val - beforeRetarget) < 1e-6, "retarget must never jump on start frame");
            Check(Math.Abs(scalar.StartV - beforeRetarget) < 1e-6, "StartV must equal current Val");

            for (int i = 0; i < 35; i++) scalar.Advance(1.0 / 60.0, 1.0, true);
            Check(scalar.IsSame && Math.Abs(scalar.Val - 100.0) < 1e-6, $"settled value={scalar.Val}");
        }

        private static void BatchControllerSelectsInkeysCurves()
        {
            var ctrl = new InkeysBatchController();

            var expand = ctrl.Resolve(fold: false, foldChanged: false, layoutChanged: true, layoutExpands: true, sideSwitch: false);
            Check(expand.Restarted && expand.ValueCurve.First == InkeysCurve.EaseOutBack, "expand should use EaseOutBack");

            ctrl.Timeline.Advance(0.10, 1.0); // 25% -> inside join window
            var joinShrink = ctrl.Resolve(fold: false, foldChanged: false, layoutChanged: true, layoutExpands: false, sideSwitch: false);
            Check(!joinShrink.Restarted && joinShrink.ValueCurve.ContinueTimelinePhase, "within 50% should join existing timeline");
            Check(joinShrink.ValueCurve.First == InkeysCurve.EaseOutCubic, "shrink should use EaseOutCubic");

            var foldDec = ctrl.Resolve(fold: true, foldChanged: true, layoutChanged: true, layoutExpands: false, sideSwitch: false);
            Check(foldDec.Restarted && foldDec.ValueCurve.First == InkeysCurve.EaseInBack, "fold should use EaseInBack");

            var flipDec = ctrl.Resolve(fold: false, foldChanged: false, layoutChanged: true, layoutExpands: false, sideSwitch: true);
            Check(flipDec.Restarted && flipDec.ValueCurve.First == InkeysCurve.EaseInCubic && flipDec.ValueCurve.Second == InkeysCurve.EaseOutBack,
                "sideSwitch should use EaseInCubic -> EaseOutBack");
            Check(flipDec.OpacityCurve.First == InkeysCurve.EaseOutSine && flipDec.OpacityCurve.Second == InkeysCurve.EaseOutSine,
                "sideSwitch opacity should use EaseOutSine -> EaseOutSine");
        }

        private static void OpacityCurvesMatchInkeysFormulas()
        {
            // Fold (1 -> 0, EaseInSine): 1 - (1 - cos(pi*t/2)) = cos(pi*t/2)
            double foldAtHalf = 1.0 - InkeysCurveMath.Apply(InkeysCurve.EaseInSine, 0.5);
            Check(Math.Abs(foldAtHalf - Math.Cos(Math.PI / 4.0)) < 1e-6, $"fold EaseInSine(0.5)={foldAtHalf:F6}");

            // Unfold / Expand (0 -> 1, EaseOutSine): sin(pi*t/2)
            double expandAtQuarter = InkeysCurveMath.Apply(InkeysCurve.EaseOutSine, 0.25);
            Check(Math.Abs(expandAtQuarter - Math.Sin(Math.PI / 8.0)) < 1e-6, $"expand EaseOutSine(0.25)={expandAtQuarter:F6}");

            // Mode Shrink (1 -> 0, EaseOutCubic): (1 - t)^3
            double shrinkAtQuarter = 1.0 - InkeysCurveMath.Apply(InkeysCurve.EaseOutCubic, 0.25);
            Check(Math.Abs(shrinkAtQuarter - 0.75 * 0.75 * 0.75) < 1e-6, $"shrink EaseOutCubic(0.25)={shrinkAtQuarter:F6}");
        }

        private static void EdgeGeometryAutoFlipBackBehavior()
        {
            var appearance = new Appearance();
            Check(appearance.AutoFlipWhenSpaceInsufficient, "AutoFlipWhenSpaceInsufficient should default to true");
            Check(!appearance.AutoFlipBackWhenSpaceSufficient, "AutoFlipBackWhenSpaceSufficient should default to false");

            // screen=1000, extent=300, head=50 -> tools=250
            // 1) 预设 Right (preferEnd=false)：右边缘空间不足 -> 翻转到 headAtEnd=true
            bool flipped = FloatingBarEdgeGeometry.ChooseHeadAtEnd(
                head: 940, extent: 300, headExtent: 50, screenExtent: 1000,
                headAtEnd: false, preferEnd: false, flipBackWhenSpaceSufficient: false);
            Check(flipped, "must flip when right edge space is insufficient");

            // 2) 默认关闭「空间充足时自动翻回」：移回屏幕中央（两侧都远超 250）仍保持已翻转方向
            bool staysFlipped = FloatingBarEdgeGeometry.ChooseHeadAtEnd(
                head: 475, extent: 300, headExtent: 50, screenExtent: 1000,
                headAtEnd: true, preferEnd: false, flipBackWhenSpaceSufficient: false);
            Check(staysFlipped, "must stay flipped in center when flipBackWhenSpaceSufficient is false");

            // 3) 默认关闭「空间充足时自动翻回」，但移到左边缘导致当前侧空间不足 -> 必须翻转回 headAtEnd=false
            bool flipsAtOtherEdge = FloatingBarEdgeGeometry.ChooseHeadAtEnd(
                head: 10, extent: 300, headExtent: 50, screenExtent: 1000,
                headAtEnd: true, preferEnd: false, flipBackWhenSpaceSufficient: false);
            Check(!flipsAtOtherEdge, "must flip back when opposite edge lacks space");

            // 4) 开启「空间充足时自动翻回」：滞回阈值内（opposite=260 < 270）保持，超过滞回阈值（center）翻回预设方向
            bool hysteresisHold = FloatingBarEdgeGeometry.ChooseHeadAtEnd(
                head: 690, extent: 300, headExtent: 50, screenExtent: 1000,
                headAtEnd: true, preferEnd: false, flipBackWhenSpaceSufficient: true);
            Check(hysteresisHold, "must hold inside 20px hysteresis band");

            bool flipsBack = FloatingBarEdgeGeometry.ChooseHeadAtEnd(
                head: 475, extent: 300, headExtent: 50, screenExtent: 1000,
                headAtEnd: true, preferEnd: false, flipBackWhenSpaceSufficient: true);
            Check(!flipsBack, "must flip back to preferred side when flipBackWhenSpaceSufficient is true");
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine($"PASS {name}");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"FAIL {name}: {ex.Message}");
                Environment.ExitCode = 1;
                throw;
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
