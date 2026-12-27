// InkeysStrokeWidthEstimator.cs
// Stroke width estimation (raw-input speed mapping with SmoothStep, exponential lag filter,
// dual time/spatial radius transition clamping, terminal tip taper, capsule tangency projection,
// and per-device width mode resolution) ported and adapted from Inkeys (https://github.com/Alan-CRL/Inkeys):
//   - Inkeys/Drawing/Draw3/Draw3.StrokeGeometry.cpp
//   - Inkeys/Drawing/Draw3/Draw3.InkPrediction.cpp
// Copyright (c) 2023-2026 AlanCRL Studio. Licensed under GPL-3.0.

using System;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;

namespace Ink_Canvas.Helpers
{
    internal enum StrokeInputSourceKind
    {
        Mouse = 0,
        Touch = 1,
        Pen = 2
    }

    internal enum InkStrokeWidthMode
    {
        Fixed = 0,
        SimulatedPressure = 1,
        HardwarePressure = 2
    }

    /// <summary>
    /// 统一笔锋估算器（移植自 Inkeys Draw3）：
    /// <list type="bullet">
    /// <item><description><see cref="InkStrokeWidthMode.SimulatedPressure"/>：使用原始输入速度经 SmoothStep 映射到 0.8x~1.4x 基准笔宽，配合 60ms 指数低通与时间/空间双重限速，抬笔按 55ms 末段柔和收锋并做公切线投影。</description></item>
    /// <item><description><see cref="InkStrokeWidthMode.HardwarePressure"/>：保留设备真实硬件压感（0.25 + 1.5 * clamp(p, 0, 1) 与 WPF/GPU 着色器完全一致），叠加轻量时间/空间限速抑制 ADC 抖动。</description></item>
    /// <item><description><see cref="InkStrokeWidthMode.Fixed"/>：固定基准粗细（PressureFactor = 0.5）。</description></item>
    /// </list>
    /// </summary>
    internal sealed class InkeysStrokeWidthEstimator
    {
        internal const float SimulatedMinScale = 0.8f;
        internal const float SimulatedMaxScale = 1.4f;
        internal const float ExpectedSpeedDipPerSec = 500.0f;
        internal const float SimulatedLagTauSeconds = 0.060f;
        internal const float MaxDiameterChangePerBaseDiameterPerSecond = 3.0f;
        internal const float HardwareMaxDiameterChangePerBaseDiameterPerSecond = 18.0f;
        internal const float MaxRadiusChangePerPixel = 0.35f;
        internal const float CapsuleTangencySlope = 0.95f;
        internal const double TerminalTipTaperDurationSeconds = 0.055;
        internal const float TerminalTipMinScale = 0.28f;

        private float _baseDiameter = 3.0f;
        private float _minDiameter = 2.4f;
        private float _maxDiameter = 4.2f;
        private float _expectedSpeed = ExpectedSpeedDipPerSec;
        private float _currentDiameter = 3.0f;

        private bool _hasSample;
        private bool _hasRawInput;
        private bool _allowTouchHardwareUpgrade;
        private float _lastInputSpeed = -1.0f;
        private Point _lastRawPoint;
        private double _lastRawTime;
        private Point _lastModeledPoint;
        private double _lastModeledTime;

        private readonly System.Collections.Generic.List<double> _pointTimes = new();

        public InkStrokeWidthMode Mode { get; private set; } = InkStrokeWidthMode.Fixed;
        public float BaseDiameter => _baseDiameter;
        public float CurrentDiameter => _currentDiameter;

        /// <summary>WPF / GPU 干墨迹着色器统一压感宽度公式：0.25 + 1.5 * clamp(p, 0, 1)。</summary>
        internal static float PressureFactorToScale(float pressureFactor)
        {
            if (!float.IsFinite(pressureFactor)) return 1.0f;
            return 0.25f + 1.5f * Math.Clamp(pressureFactor, 0.0f, 1.0f);
        }

        /// <summary>宽度倍率反算为 WPF PressureFactor，保证湿墨、GPU 干墨与 .uink 导出零跳变。</summary>
        internal static float ScaleToPressureFactor(float widthScale)
        {
            if (!float.IsFinite(widthScale)) return 0.5f;
            return Math.Clamp((widthScale - 0.25f) / 1.5f, 0.01f, 1.0f);
        }

        internal static bool HasRealPressureVariation(float rawPressure)
        {
            return float.IsFinite(rawPressure) && rawPressure > 0.0f && Math.Abs(rawPressure - 0.5f) > 0.02f;
        }

        internal static InkStrokeWidthMode ResolveMode(
            Settings settings,
            StrokeInputSourceKind source,
            float rawPressure,
            bool isHighlighter)
        {
            if (isHighlighter)
                return InkStrokeWidthMode.Fixed;

            var canvas = settings?.Canvas;
            if (canvas == null)
                return source == StrokeInputSourceKind.Pen && float.IsFinite(rawPressure) && rawPressure > 0.0f
                    ? InkStrokeWidthMode.HardwarePressure
                    : InkStrokeWidthMode.SimulatedPressure;

            if (canvas.DisablePressure)
                return InkStrokeWidthMode.Fixed;

            int pointerMode = canvas.PointerBrushTipMode;
            // 兼容未迁移的旧调用/单测直接设置 InkStyle == 2。
            if (pointerMode != 1 && canvas.InkStyle == 2)
                pointerMode = 1;

            InkStrokeWidthMode pointerFallback = pointerMode == 1
                ? InkStrokeWidthMode.Fixed
                : InkStrokeWidthMode.SimulatedPressure;

            if (source == StrokeInputSourceKind.Mouse)
                return pointerFallback;

            if (source == StrokeInputSourceKind.Touch)
            {
                if (HasRealPressureVariation(rawPressure))
                {
                    return canvas.PenPressureWidthMode switch
                    {
                        2 => InkStrokeWidthMode.Fixed,
                        1 => InkStrokeWidthMode.SimulatedPressure,
                        _ => InkStrokeWidthMode.HardwarePressure
                    };
                }
                return pointerFallback;
            }

            // Pen / Stylus
            return canvas.PenPressureWidthMode switch
            {
                2 => InkStrokeWidthMode.Fixed,
                1 => InkStrokeWidthMode.SimulatedPressure,
                _ => (float.IsFinite(rawPressure) && rawPressure >= 0.0f && rawPressure <= 1.0f)
                    ? InkStrokeWidthMode.HardwarePressure
                    : pointerFallback
            };
        }

        internal float Begin(
            Point point,
            float baseDiameter,
            double timeSeconds,
            InkStrokeWidthMode mode,
            float rawPressure,
            bool allowTouchHardwareUpgrade = false,
            float expectedSpeed = ExpectedSpeedDipPerSec)
        {
            _baseDiameter = Math.Max(0.35f, float.IsFinite(baseDiameter) ? baseDiameter : 3.0f);
            _minDiameter = _baseDiameter * SimulatedMinScale;
            _maxDiameter = _baseDiameter * SimulatedMaxScale;
            _expectedSpeed = Math.Max(1.0f, expectedSpeed);
            Mode = mode;
            _allowTouchHardwareUpgrade = allowTouchHardwareUpgrade && mode != InkStrokeWidthMode.Fixed;

            _hasSample = true;
            _hasRawInput = true;
            _lastInputSpeed = -1.0f;
            _lastRawPoint = point;
            _lastRawTime = timeSeconds;
            _lastModeledPoint = point;
            _lastModeledTime = timeSeconds;
            _pointTimes.Clear();
            _pointTimes.Add(timeSeconds);

            if (mode == InkStrokeWidthMode.HardwarePressure && float.IsFinite(rawPressure) && rawPressure > 0.0f)
            {
                float safe = Math.Clamp(rawPressure, 0.0f, 1.0f);
                _currentDiameter = _baseDiameter * PressureFactorToScale(safe);
                return safe;
            }

            _currentDiameter = _baseDiameter;
            return 0.5f;
        }

        internal void ObserveRawInput(Point rawPoint, float rawPressure, double timeSeconds)
        {
            if (!_hasRawInput)
            {
                _hasRawInput = true;
                _lastRawPoint = rawPoint;
                _lastRawTime = timeSeconds;
                _lastInputSpeed = -1.0f;
                return;
            }

            if (_allowTouchHardwareUpgrade && HasRealPressureVariation(rawPressure))
            {
                Mode = InkStrokeWidthMode.HardwarePressure;
                _allowTouchHardwareUpgrade = false;
            }

            double dt = timeSeconds - _lastRawTime;
            if (dt > 1e-6)
            {
                double dist = Hypot(rawPoint.X - _lastRawPoint.X, rawPoint.Y - _lastRawPoint.Y);
                _lastInputSpeed = (float)(dist / dt);
            }

            _lastRawPoint = rawPoint;
            _lastRawTime = timeSeconds;
        }

        internal float AppendModeledPoint(Point point, float rawPressure, double timeSeconds)
        {
            if (!_hasSample)
                return Begin(point, _baseDiameter, timeSeconds, Mode, rawPressure, _allowTouchHardwareUpgrade, _expectedSpeed);

            double deltaTime = Math.Max(0.0, timeSeconds - _lastModeledTime);
            float pointDistance = (float)Hypot(point.X - _lastModeledPoint.X, point.Y - _lastModeledPoint.Y);

            float outPressure;
            switch (Mode)
            {
                case InkStrokeWidthMode.Fixed:
                    _currentDiameter = _baseDiameter;
                    outPressure = 0.5f;
                    break;

                case InkStrokeWidthMode.HardwarePressure:
                    if (float.IsFinite(rawPressure) && rawPressure > 0.0f)
                    {
                        float clamped = Math.Clamp(rawPressure, 0.0f, 1.0f);
                        float targetDiameter = _baseDiameter * PressureFactorToScale(clamped);
                        bool useTimeClamp = deltaTime >= 0.0005;
                        _currentDiameter = 2.0f * ClampRadiusTransition(
                            _currentDiameter * 0.5f,
                            targetDiameter * 0.5f,
                            _baseDiameter,
                            pointDistance,
                            deltaTime,
                            HardwareMaxDiameterChangePerBaseDiameterPerSecond,
                            useTimeClamp);
                        outPressure = ScaleToPressureFactor(_currentDiameter / _baseDiameter);
                    }
                    else
                    {
                        outPressure = ScaleToPressureFactor(_currentDiameter / _baseDiameter);
                    }
                    break;

                case InkStrokeWidthMode.SimulatedPressure:
                default:
                    if (_lastInputSpeed >= 0.0f)
                    {
                        float targetDiameter = Lerp(
                            _maxDiameter,
                            _minDiameter,
                            SmoothStep01(_lastInputSpeed / _expectedSpeed));
                        float alpha = Math.Clamp(
                            (float)(1.0 - Math.Exp(-deltaTime / SimulatedLagTauSeconds)),
                            0.02f,
                            0.35f);
                        float desiredDiameter = Lerp(_currentDiameter, targetDiameter, alpha);
                        _currentDiameter = 2.0f * ClampRadiusTransition(
                            _currentDiameter * 0.5f,
                            desiredDiameter * 0.5f,
                            _baseDiameter,
                            pointDistance,
                            deltaTime,
                            MaxDiameterChangePerBaseDiameterPerSecond,
                            useTimeClamp: deltaTime > 0.0);
                    }
                    outPressure = ScaleToPressureFactor(_currentDiameter / _baseDiameter);
                    break;
            }

            _lastModeledPoint = point;
            _lastModeledTime = timeSeconds;
            _pointTimes.Add(timeSeconds);
            return outPressure;
        }

        internal void ApplyTerminalTipTaper(Stroke stroke)
        {
            if (Mode != InkStrokeWidthMode.SimulatedPressure || stroke?.StylusPoints == null)
                return;

            var pts = stroke.StylusPoints;
            int count = pts.Count;
            if (count < 2) return;

            var radii = new float[count];
            var xs = new double[count];
            var ys = new double[count];
            var times = new double[count];
            float baseRadius = _baseDiameter * 0.5f;

            for (int i = 0; i < count; i++)
            {
                xs[i] = pts[i].X;
                ys[i] = pts[i].Y;
                radii[i] = baseRadius * PressureFactorToScale(pts[i].PressureFactor);
                times[i] = i < _pointTimes.Count
                    ? _pointTimes[i]
                    : (i > 0 ? times[i - 1] + 0.004 : 0.0);
            }

            ApplyLiveTipTaper(radii, times, TerminalTipTaperDurationSeconds);
            EnforceCapsuleTangency(radii, xs, ys);

            var updated = new StylusPointCollection(count);
            for (int i = 0; i < count; i++)
            {
                float pf = ScaleToPressureFactor((radii[i] * 2.0f) / _baseDiameter);
                updated.Add(new StylusPoint(xs[i], ys[i], pf));
            }
            stroke.StylusPoints = updated;
            if (stroke.DrawingAttributes != null)
                stroke.DrawingAttributes.IgnorePressure = false;
        }

        internal static void ApplyOfflineSimulatedPressure(Stroke stroke, double sampleRateHz = 120.0)
            => ApplyOfflineSimulatedPressure(stroke, pointTimesSeconds: null, fallbackSampleRateHz: sampleRateHz);

        internal static void ApplyOfflineSimulatedPressure(
            Stroke stroke,
            System.Collections.Generic.IReadOnlyList<double> pointTimesSeconds,
            double fallbackSampleRateHz = 120.0)
        {
            if (stroke?.StylusPoints == null) return;
            var pts = stroke.StylusPoints;
            int count = pts.Count;
            if (count < 2) return;

            bool useProvidedTimes = pointTimesSeconds != null && pointTimesSeconds.Count == count;
            float baseDiameter = (float)Math.Max(0.35, stroke.DrawingAttributes?.Width ?? 3.0);
            double dt = 1.0 / Math.Max(30.0, fallbackSampleRateHz);
            var estimator = new InkeysStrokeWidthEstimator();
            var updated = new StylusPointCollection(count);

            double t0 = useProvidedTimes && double.IsFinite(pointTimesSeconds[0]) ? pointTimesSeconds[0] : 0.0;
            float p0 = estimator.Begin(pts[0].ToPoint(), baseDiameter, t0, InkStrokeWidthMode.SimulatedPressure, 0.5f);
            updated.Add(new StylusPoint(pts[0].X, pts[0].Y, p0));

            double prevTime = t0;
            for (int i = 1; i < count; i++)
            {
                double t;
                if (useProvidedTimes && double.IsFinite(pointTimesSeconds[i]) && pointTimesSeconds[i] >= prevTime)
                {
                    t = pointTimesSeconds[i];
                }
                else
                {
                    t = prevTime + dt;
                }
                prevTime = t;
                var pt = pts[i].ToPoint();
                estimator.ObserveRawInput(pt, 0.5f, t);
                float pf = estimator.AppendModeledPoint(pt, 0.5f, t);
                updated.Add(new StylusPoint(pt.X, pt.Y, pf));
            }

            stroke.StylusPoints = updated;
            estimator.ApplyTerminalTipTaper(stroke);
            if (stroke.DrawingAttributes != null)
                stroke.DrawingAttributes.IgnorePressure = false;
        }

        internal static void ApplyOfflineHardwareSmoothing(Stroke stroke)
        {
            if (stroke?.StylusPoints == null) return;
            var pts = stroke.StylusPoints;
            int count = pts.Count;
            if (count < 2) return;

            float baseDiameter = (float)Math.Max(0.35, stroke.DrawingAttributes?.Width ?? 3.0);
            var updated = new StylusPointCollection(count);

            float prevPressure = float.IsFinite(pts[0].PressureFactor) && pts[0].PressureFactor > 0f
                ? Math.Clamp(pts[0].PressureFactor, 0f, 1f)
                : 0.5f;
            float prevRadius = baseDiameter * 0.5f * PressureFactorToScale(prevPressure);
            Point prevPt = pts[0].ToPoint();
            updated.Add(new StylusPoint(prevPt.X, prevPt.Y, prevPressure));

            // 离线笔画没有真实时间戳，只做空间公切线限速（0.35 * dist），避免用假 120Hz 把快速重压压平。
            for (int i = 1; i < count; i++)
            {
                Point pt = pts[i].ToPoint();
                float dist = (float)Hypot(pt.X - prevPt.X, pt.Y - prevPt.Y);
                float rawPf = float.IsFinite(pts[i].PressureFactor) && pts[i].PressureFactor > 0f
                    ? Math.Clamp(pts[i].PressureFactor, 0f, 1f)
                    : prevPressure;
                float targetRadius = baseDiameter * 0.5f * PressureFactorToScale(rawPf);
                float nextRadius = ClampRadiusTransition(
                    prevRadius, targetRadius, baseDiameter, dist, 0.0,
                    HardwareMaxDiameterChangePerBaseDiameterPerSecond, useTimeClamp: false);
                float nextPf = ScaleToPressureFactor((nextRadius * 2.0f) / baseDiameter);
                updated.Add(new StylusPoint(pt.X, pt.Y, nextPf));
                prevPt = pt;
                prevRadius = nextRadius;
                prevPressure = nextPf;
            }

            stroke.StylusPoints = updated;
            if (stroke.DrawingAttributes != null)
                stroke.DrawingAttributes.IgnorePressure = false;
        }

        internal static float ClampRadiusTransition(
            float previousRadius,
            float desiredRadius,
            float baseDiameter,
            float pointDistance,
            double deltaTime,
            float maxDiameterChangePerBaseDiameterPerSecond = MaxDiameterChangePerBaseDiameterPerSecond,
            bool useTimeClamp = true)
        {
            float maxRadiusDeltaByDistance = MaxRadiusChangePerPixel * Math.Max(0.0f, pointDistance);
            float maxRadiusDelta = maxRadiusDeltaByDistance;
            if (useTimeClamp)
            {
                float maxRadiusDeltaByTime = 0.5f * Math.Max(0.0f, baseDiameter)
                    * maxDiameterChangePerBaseDiameterPerSecond
                    * (float)Math.Max(0.0, deltaTime);
                maxRadiusDelta = Math.Min(maxRadiusDeltaByTime, maxRadiusDeltaByDistance);
            }
            return previousRadius + Math.Clamp(desiredRadius - previousRadius, -maxRadiusDelta, maxRadiusDelta);
        }

        internal static float ClampRadiusByDistance(float previousRadius, float desiredRadius, float pointDistance)
        {
            if (pointDistance <= 0.000001f) return previousRadius;
            float maxRadiusDelta = CapsuleTangencySlope * pointDistance;
            return previousRadius + Math.Clamp(desiredRadius - previousRadius, -maxRadiusDelta, maxRadiusDelta);
        }

        internal static void EnforceCapsuleTangency(float[] radii, double[] xs, double[] ys)
        {
            int count = radii.Length;
            if (count < 2) return;

            for (int i = 1; i < count; i++)
            {
                float dist = (float)Hypot(xs[i] - xs[i - 1], ys[i] - ys[i - 1]);
                radii[i] = ClampRadiusByDistance(radii[i - 1], radii[i], dist);
            }
            for (int i = count - 1; i > 0; i--)
            {
                float dist = (float)Hypot(xs[i] - xs[i - 1], ys[i] - ys[i - 1]);
                radii[i - 1] = ClampRadiusByDistance(radii[i], radii[i - 1], dist);
            }
        }

        internal static void ApplyLiveTipTaper(float[] radii, double[] times, double liveTipDurationSeconds)
        {
            int count = radii.Length;
            if (count < 2 || liveTipDurationSeconds <= 0.0) return;

            double endTime = times[count - 1];
            double tipStartTime = endTime - liveTipDurationSeconds;
            int firstTipIndex = count - 1;
            while (firstTipIndex > 0 && times[firstTipIndex - 1] >= tipStartTime)
                firstTipIndex--;

            double actualTipSpan = Math.Max(0.0, endTime - times[firstTipIndex]);
            float spanRatio = SmoothStep01((float)(actualTipSpan / liveTipDurationSeconds));
            float newestScale = Lerp(1.0f, TerminalTipMinScale, spanRatio);

            for (int i = firstTipIndex; i < count; i++)
            {
                float ageRatio = actualTipSpan > 0.000001
                    ? (float)((endTime - times[i]) / actualTipSpan)
                    : 0.0f;
                radii[i] *= Lerp(newestScale, 1.0f, SmoothStep01(ageRatio));
            }
        }

        private static double Hypot(double dx, double dy) => Math.Sqrt(dx * dx + dy * dy);

        private static float Lerp(float from, float to, float ratio) => from + (to - from) * ratio;

        private static float SmoothStep01(float value)
        {
            value = Math.Clamp(value, 0.0f, 1.0f);
            return value * value * (3.0f - 2.0f * value);
        }
    }
}
