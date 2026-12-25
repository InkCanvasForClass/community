using System;
using System.Diagnostics;
using System.Windows;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Time-aware low-pass filter for touch-driven window dragging.
    /// Touch digitizers report substantially more sub-pixel jitter than a mouse,
    /// which becomes visible when those samples directly drive SetWindowPos.
    /// </summary>
    internal sealed class TouchDragMotionFilter
    {
        private const double BaseTimeConstantSeconds = 0.020;
        private const double FastFollowThresholdPx = 4.0;
        private const double FastFollowRangePx = 16.0;
        private const double MaximumAlpha = 0.90;
        private const double MaxSampleGapSeconds = 0.25;

        private bool _initialized;
        private long _lastTimestamp;
        private double _x;
        private double _y;

        internal void Reset(Point value, long timestamp = 0)
        {
            _initialized = true;
            _lastTimestamp = timestamp > 0 ? timestamp : Stopwatch.GetTimestamp();
            _x = value.X;
            _y = value.Y;
        }

        internal Point Filter(Point value, long timestamp)
        {
            if (!_initialized)
            {
                Reset(value, timestamp);
                return value;
            }

            double elapsed = (timestamp > _lastTimestamp)
                ? (timestamp - _lastTimestamp) / (double)Stopwatch.Frequency
                : 0;
            if (!(elapsed > 0) || !double.IsFinite(elapsed) || elapsed > MaxSampleGapSeconds)
            {
                Reset(value, timestamp);
                return value;
            }

            double distance = Math.Sqrt(
                (value.X - _x) * (value.X - _x) + (value.Y - _y) * (value.Y - _y));
            double baseAlpha = 1.0 - Math.Exp(-elapsed / BaseTimeConstantSeconds);
            double fastFollow = Math.Clamp(
                (distance - FastFollowThresholdPx) / FastFollowRangePx, 0.0, 1.0);
            double alpha = baseAlpha + (MaximumAlpha - baseAlpha) * fastFollow;
            _x += (value.X - _x) * alpha;
            _y += (value.Y - _y) * alpha;
            _lastTimestamp = timestamp;
            return new Point(_x, _y);
        }
    }
}
