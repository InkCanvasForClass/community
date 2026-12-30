using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private readonly struct BoothGestureFrame
        {
            public BoothGestureFrame(Point origin, double deltaX, double deltaY, double scale)
            {
                Origin = origin;
                DeltaX = deltaX;
                DeltaY = deltaY;
                Scale = scale;
            }

            public Point Origin { get; }
            public double DeltaX { get; }
            public double DeltaY { get; }
            public double Scale { get; }
        }

        /// <summary>
        /// Smooths two-palm / multi-finger booth gestures. Contacts are split into two robust
        /// clusters along the dominant axis so noisy palm fingertips average out instead of
        /// driving the preview with whichever two contacts happened to arrive first.
        /// </summary>
        private sealed class BoothGestureStabilizer
        {
            private const double SingleContactCenterBlend = 0.65;
            private const double MultiContactCenterBlend = 0.3;
            private const double SpanBlend = 0.24;
            private const double MaxCenterDelta = 22.0;
            private const double MaxScaleRatio = 1.09;
            private const double CenterDeadband = 0.2;
            private const double ScaleDeadbandLog = 0.0018;

            private readonly List<(double Projection, Point Point)> _projected =
                new List<(double Projection, Point Point)>(16);
            private double[] _medianXs = new double[16];
            private double[] _medianYs = new double[16];
            private bool _hasAnchor;
            private bool _multiContact;
            private Point _center;
            private double _span;

            public void Reset()
            {
                _hasAnchor = false;
                _multiContact = false;
                _center = default;
                _span = 0;
            }

            public BoothGestureFrame Update(IReadOnlyList<Point> points)
            {
                if (points == null || points.Count == 0)
                {
                    Reset();
                    return new BoothGestureFrame(default, 0, 0, 1);
                }

                ComputeClusters(points, out Point rawCenter, out double rawSpan, out bool multi);
                if (!_hasAnchor || multi != _multiContact)
                {
                    _hasAnchor = true;
                    _multiContact = multi;
                    _center = rawCenter;
                    _span = multi ? Math.Max(rawSpan, 1.0) : 0;
                    return new BoothGestureFrame(_center, 0, 0, 1);
                }

                var previousCenter = _center;
                double centerBlend = multi ? MultiContactCenterBlend : SingleContactCenterBlend;
                double desiredX = previousCenter.X + (rawCenter.X - previousCenter.X) * centerBlend;
                double desiredY = previousCenter.Y + (rawCenter.Y - previousCenter.Y) * centerBlend;
                var delta = new Vector(desiredX - previousCenter.X, desiredY - previousCenter.Y);
                double deltaLength = delta.Length;
                if (deltaLength > MaxCenterDelta)
                {
                    delta *= MaxCenterDelta / deltaLength;
                    desiredX = previousCenter.X + delta.X;
                    desiredY = previousCenter.Y + delta.Y;
                }
                if (delta.Length < CenterDeadband)
                {
                    delta = default;
                    desiredX = previousCenter.X;
                    desiredY = previousCenter.Y;
                }
                _center = new Point(desiredX, desiredY);

                double scale = 1;
                if (multi && _span > 1.0 && rawSpan > 1.0)
                {
                    double desiredSpan = _span + (rawSpan - _span) * SpanBlend;
                    double ratio = desiredSpan / _span;
                    ratio = Math.Max(1.0 / MaxScaleRatio, Math.Min(MaxScaleRatio, ratio));
                    if (Math.Abs(Math.Log(ratio)) < ScaleDeadbandLog)
                    {
                        ratio = 1;
                    }
                    else
                    {
                        _span *= ratio;
                        scale = ratio;
                    }
                }
                else if (!multi)
                {
                    _span = 0;
                }

                return new BoothGestureFrame(previousCenter, delta.X, delta.Y, scale);
            }

            private void ComputeClusters(IReadOnlyList<Point> points,
                out Point center, out double span, out bool multi)
            {
                int count = points.Count;
                if (count == 1)
                {
                    center = points[0];
                    span = 0;
                    multi = false;
                    return;
                }

                double meanX = 0, meanY = 0;
                for (int i = 0; i < count; i++)
                {
                    meanX += points[i].X;
                    meanY += points[i].Y;
                }
                meanX /= count;
                meanY /= count;

                double varX = 0, varXY = 0, varY = 0;
                for (int i = 0; i < count; i++)
                {
                    double dx = points[i].X - meanX;
                    double dy = points[i].Y - meanY;
                    varX += dx * dx;
                    varXY += dx * dy;
                    varY += dy * dy;
                }

                double angle = 0.5 * Math.Atan2(2 * varXY, varX - varY);
                double axisX = Math.Cos(angle);
                double axisY = Math.Sin(angle);
                _projected.Clear();
                for (int i = 0; i < count; i++)
                    _projected.Add((points[i].X * axisX + points[i].Y * axisY, points[i]));
                _projected.Sort((a, b) => a.Projection.CompareTo(b.Projection));

                double totalSpread = _projected[count - 1].Projection - _projected[0].Projection;
                if (totalSpread < 1.0)
                {
                    center = new Point(meanX, meanY);
                    span = 0;
                    multi = false;
                    return;
                }

                int split = 1;
                double bestGap = -1;
                for (int i = 1; i < count; i++)
                {
                    double gap = _projected[i].Projection - _projected[i - 1].Projection;
                    if (gap > bestGap)
                    {
                        bestGap = gap;
                        split = i;
                    }
                }

                Point first = ClusterMedian(0, split);
                Point second = ClusterMedian(split, count - split);
                span = Math.Sqrt(
                    (second.X - first.X) * (second.X - first.X)
                    + (second.Y - first.Y) * (second.Y - first.Y));
                center = new Point((first.X + second.X) * 0.5, (first.Y + second.Y) * 0.5);
                multi = span > 1.0;
            }

            private Point ClusterMedian(int start, int count)
            {
                if (_medianXs.Length < count)
                {
                    int size = Math.Max(count, _medianXs.Length * 2);
                    _medianXs = new double[size];
                    _medianYs = new double[size];
                }
                for (int i = 0; i < count; i++)
                {
                    Point point = _projected[start + i].Point;
                    _medianXs[i] = point.X;
                    _medianYs[i] = point.Y;
                }
                Array.Sort(_medianXs, 0, count);
                Array.Sort(_medianYs, 0, count);
                int middle = count / 2;
                double x = count % 2 == 0 ? (_medianXs[middle - 1] + _medianXs[middle]) * 0.5 : _medianXs[middle];
                double y = count % 2 == 0 ? (_medianYs[middle - 1] + _medianYs[middle]) * 0.5 : _medianYs[middle];
                return new Point(x, y);
            }
        }

        private const double BoothRoamInertiaMinVelocity = 140.0;
        private const double BoothRoamInertiaMaxVelocity = 2800.0;
        private const double BoothRoamInertiaMinLogScaleRate = 0.12;
        private const double BoothRoamInertiaMaxLogScaleRate = 2.2;
        private const double BoothRoamInertiaStopVelocity = 28.0;
        private const double BoothRoamInertiaStopLogScaleRate = 0.03;
        private const double BoothRoamInertiaDecayPerSecond = 4.2;
        private const long BoothRoamMotionRecentMs = 90;

        private BoothGestureStabilizer _boothDirectGestureStabilizer;
        private BoothGestureStabilizer _boothRawGestureStabilizer;
        private List<Point> _boothGesturePointBuffer;
        private bool _boothRoamInertiaActive;
        private bool _boothRoamInertiaRenderingAttached;
        private bool _boothDirectGestureHasMoved;
        private bool _boothRawGestureHasMoved;
        private long _boothRoamInertiaLastTimestamp;
        private double _boothRoamInertiaVelocityX;
        private double _boothRoamInertiaVelocityY;
        private double _boothRoamInertiaLogScaleRate;
        private Point _boothRoamInertiaAnchor;
        private long _boothRoamMotionLastTick;
        private double _boothRoamVelocityX;
        private double _boothRoamVelocityY;
        private double _boothRoamLogScaleRate;
        private Point _boothRoamLastAnchor;

        private BoothGestureStabilizer DirectBoothGestureStabilizer =>
            _boothDirectGestureStabilizer ??= new BoothGestureStabilizer();

        private BoothGestureStabilizer RawBoothGestureStabilizer =>
            _boothRawGestureStabilizer ??= new BoothGestureStabilizer();

        private List<Point> BoothGesturePointBuffer =>
            _boothGesturePointBuffer ??= new List<Point>(16);

        private void StabilizeBoothManipulationDelta(ref double dx, ref double dy, ref double scale)
        {
            if (!double.IsFinite(dx)) dx = 0;
            if (!double.IsFinite(dy)) dy = 0;
            if (!double.IsFinite(scale) || scale <= 0) scale = 1;
            dx = Math.Max(-48.0, Math.Min(48.0, dx));
            dy = Math.Max(-48.0, Math.Min(48.0, dy));
            scale = Math.Max(0.9, Math.Min(1.1, scale));
            if (Math.Abs(dx) < 0.15) dx = 0;
            if (Math.Abs(dy) < 0.15) dy = 0;
            if (Math.Abs(Math.Log(scale)) < 0.0018) scale = 1;
        }

        private void AnchorDirectBoothGestureStabilizer()
        {
            var points = BoothGesturePointBuffer;
            points.Clear();
            if (_boothTouchContacts != null)
            {
                foreach (var contact in _boothTouchContacts)
                    points.Add(contact.Value);
            }
            if (points.Count == 0)
            {
                DirectBoothGestureStabilizer.Reset();
                return;
            }
            DirectBoothGestureStabilizer.Reset();
            DirectBoothGestureStabilizer.Update(points);
        }

        private BoothGestureFrame SampleDirectBoothGesture()
        {
            var points = BoothGesturePointBuffer;
            points.Clear();
            if (_boothTouchContacts != null)
            {
                foreach (var contact in _boothTouchContacts)
                    points.Add(contact.Value);
            }
            return DirectBoothGestureStabilizer.Update(points);
        }

        private void AnchorRawBoothGestureStabilizer()
        {
            var points = BoothGesturePointBuffer;
            points.Clear();
            if (_rawContacts != null)
            {
                foreach (var pair in _rawContacts)
                {
                    if (pair.Value.SuppressedByUi || pair.Value.IsPen) continue;
                    points.Add(new Point(pair.Value.LastX, pair.Value.LastY));
                }
            }
            if (points.Count == 0)
            {
                RawBoothGestureStabilizer.Reset();
                return;
            }
            RawBoothGestureStabilizer.Reset();
            RawBoothGestureStabilizer.Update(points);
        }

        private BoothGestureFrame SampleRawBoothGesture()
        {
            var points = BoothGesturePointBuffer;
            points.Clear();
            if (_rawContacts != null)
            {
                foreach (var pair in _rawContacts)
                {
                    if (pair.Value.SuppressedByUi || pair.Value.IsPen) continue;
                    points.Add(new Point(pair.Value.LastX, pair.Value.LastY));
                }
            }
            return RawBoothGestureStabilizer.Update(points);
        }

        private void UpdateRawBoothGestureFromContacts()
        {
            var frame = SampleRawBoothGesture();
            if (frame.DeltaX == 0 && frame.DeltaY == 0
                && Math.Abs(frame.Scale - 1.0) < 0.0001)
                return;
            UpdateRawBoothGesture(frame.Origin.X, frame.Origin.Y,
                frame.DeltaX, frame.DeltaY, frame.Scale);
            _boothRawGestureHasMoved = true;
        }

        private void ResetBoothRoamMotionTracker()
        {
            _boothRoamMotionLastTick = 0;
            _boothRoamVelocityX = 0;
            _boothRoamVelocityY = 0;
            _boothRoamLogScaleRate = 0;
            _boothRoamLastAnchor = default;
        }

        private void RecordBoothRoamMotion(Point origin, double deltaX, double deltaY, double scale)
        {
            if (!IsVideoBoothRoamingActive) return;
            long now = Environment.TickCount64;
            if (_boothRoamMotionLastTick == 0 || now <= _boothRoamMotionLastTick
                || now - _boothRoamMotionLastTick > 150)
            {
                _boothRoamMotionLastTick = now;
                _boothRoamVelocityX = 0;
                _boothRoamVelocityY = 0;
                _boothRoamLogScaleRate = 0;
                _boothRoamLastAnchor = origin;
                return;
            }

            long dtMs = now - _boothRoamMotionLastTick;
            _boothRoamMotionLastTick = now;
            _boothRoamLastAnchor = origin;
            double dtSeconds = dtMs / 1000.0;
            double instVx = deltaX / dtSeconds;
            double instVy = deltaY / dtSeconds;
            double instSpeed = Math.Sqrt(instVx * instVx + instVy * instVy);
            if (instSpeed > BoothRoamInertiaMaxVelocity)
            {
                double factor = BoothRoamInertiaMaxVelocity / instSpeed;
                instVx *= factor;
                instVy *= factor;
            }
            double instLogScale = scale > 0 ? Math.Log(scale) / dtSeconds : 0;
            instLogScale = Math.Max(-BoothRoamInertiaMaxLogScaleRate,
                Math.Min(BoothRoamInertiaMaxLogScaleRate, instLogScale));
            double alpha = Math.Max(0.12, Math.Min(0.85, dtMs / 45.0));
            _boothRoamVelocityX += (instVx - _boothRoamVelocityX) * alpha;
            _boothRoamVelocityY += (instVy - _boothRoamVelocityY) * alpha;
            _boothRoamLogScaleRate += (instLogScale - _boothRoamLogScaleRate) * alpha;
        }

        private bool TryStartBoothRoamInertia()
        {
            if (!IsVideoBoothRoamingActive || _boothRoamMotionLastTick == 0) return false;
            if (Environment.TickCount64 - _boothRoamMotionLastTick > BoothRoamMotionRecentMs)
                return false;

            double speed = Math.Sqrt(
                _boothRoamVelocityX * _boothRoamVelocityX
                + _boothRoamVelocityY * _boothRoamVelocityY);
            double logScaleRate = _boothRoamLogScaleRate;
            if (speed < BoothRoamInertiaMinVelocity
                && Math.Abs(logScaleRate) < BoothRoamInertiaMinLogScaleRate)
                return false;

            if (speed > BoothRoamInertiaMaxVelocity)
            {
                double factor = BoothRoamInertiaMaxVelocity / speed;
                _boothRoamVelocityX *= factor;
                _boothRoamVelocityY *= factor;
            }
            logScaleRate = Math.Max(-BoothRoamInertiaMaxLogScaleRate,
                Math.Min(BoothRoamInertiaMaxLogScaleRate, logScaleRate));

            StopBoothRoamInertia(commitPreview: false);
            _boothRoamInertiaVelocityX = _boothRoamVelocityX;
            _boothRoamInertiaVelocityY = _boothRoamVelocityY;
            _boothRoamInertiaLogScaleRate = logScaleRate;
            _boothRoamInertiaAnchor = _boothRoamLastAnchor;
            _boothRoamInertiaLastTimestamp = Stopwatch.GetTimestamp();
            _boothRoamInertiaActive = true;
            if (!_boothRoamInertiaRenderingAttached)
            {
                CompositionTarget.Rendering += BoothRoamInertia_OnRendering;
                _boothRoamInertiaRenderingAttached = true;
            }
            return true;
        }

        private void StopBoothRoamInertia(bool commitPreview)
        {
            bool wasActive = _boothRoamInertiaActive;
            _boothRoamInertiaActive = false;
            _boothRoamInertiaVelocityX = 0;
            _boothRoamInertiaVelocityY = 0;
            _boothRoamInertiaLogScaleRate = 0;
            if (_boothRoamInertiaRenderingAttached)
            {
                CompositionTarget.Rendering -= BoothRoamInertia_OnRendering;
                _boothRoamInertiaRenderingAttached = false;
            }
            if (commitPreview && wasActive)
                CommitBoothInkPreview();
        }

        private void BoothRoamInertia_OnRendering(object sender, EventArgs e)
        {
            if (!_boothRoamInertiaActive) return;
            long now = Stopwatch.GetTimestamp();
            double dt = _boothRoamInertiaLastTimestamp > 0
                ? (now - _boothRoamInertiaLastTimestamp) / (double)Stopwatch.Frequency
                : 1.0 / 60.0;
            _boothRoamInertiaLastTimestamp = now;
            StepBoothRoamInertia(dt);
        }

        private void StepBoothRoamInertia(double dtSeconds)
        {
            if (!_boothRoamInertiaActive) return;
            if (!_isVideoPresenterSpecialMode || !IsVideoBoothRoamingActive)
            {
                StopBoothRoamInertia(commitPreview: true);
                return;
            }

            dtSeconds = Math.Max(0.001, Math.Min(0.05, dtSeconds));
            double vx = _boothRoamInertiaVelocityX;
            double vy = _boothRoamInertiaVelocityY;
            double logScaleRate = _boothRoamInertiaLogScaleRate;
            double scaleFactor = Math.Exp(logScaleRate * dtSeconds);
            scaleFactor = Math.Max(0.9, Math.Min(1.1, scaleFactor));
            double newScale = Math.Max(0.1, Math.Min(10.0, _boothPreviewScale * scaleFactor));
            double ratio = _boothPreviewScale > 0 ? newScale / _boothPreviewScale : 1;
            double tx = _boothPreviewTranslateX + vx * dtSeconds;
            double ty = _boothPreviewTranslateY + vy * dtSeconds;
            if (Math.Abs(ratio - 1.0) > 0.0001)
            {
                var anchor = _boothRoamInertiaAnchor;
                tx = anchor.X - (anchor.X - tx) * ratio;
                ty = anchor.Y - (anchor.Y - ty) * ratio;
            }
            _boothPreviewScale = newScale;
            _boothPreviewTranslateX = tx;
            _boothPreviewTranslateY = ty;
            ApplyBoothPreviewTransform();
            if (_boothInkPreviewActive)
                UpdateBoothInkPreviewFromState();
            else if (inkCanvas != null && inkCanvas.Strokes.Count > 0 && EnsureBoothInkPreview())
                UpdateBoothInkPreviewFromState();

            double decay = Math.Exp(-BoothRoamInertiaDecayPerSecond * dtSeconds);
            vx *= decay;
            vy *= decay;
            logScaleRate *= decay;
            _boothRoamInertiaVelocityX = vx;
            _boothRoamInertiaVelocityY = vy;
            _boothRoamInertiaLogScaleRate = logScaleRate;
            double speed = Math.Sqrt(vx * vx + vy * vy);
            if (speed < BoothRoamInertiaStopVelocity
                && Math.Abs(logScaleRate) < BoothRoamInertiaStopLogScaleRate)
            {
                StopBoothRoamInertia(commitPreview: true);
            }
        }

        private void ClampBoothPreviewTranslation()
        {
            if (VideoPresenterSpecialModeContainer is not FrameworkElement container) return;
            double width = container.ActualWidth;
            double height = container.ActualHeight;
            if (!double.IsFinite(width) || !double.IsFinite(height) || width <= 0 || height <= 0)
                return;
            double scale = Math.Max(0.1, _boothPreviewScale);
            double scaledWidth = width * scale;
            double scaledHeight = height * scale;
            double preferredVisible = Math.Max(64, Math.Min(width, height) * 0.25);
            double visibleX = Math.Min(preferredVisible, scaledWidth);
            double visibleY = Math.Min(preferredVisible, scaledHeight);
            double minX = visibleX - scaledWidth;
            double maxX = width - visibleX;
            double minY = visibleY - scaledHeight;
            double maxY = height - visibleY;
            if (double.IsFinite(_boothPreviewTranslateX))
                _boothPreviewTranslateX = Math.Max(minX, Math.Min(maxX, _boothPreviewTranslateX));
            else
                _boothPreviewTranslateX = 0;
            if (double.IsFinite(_boothPreviewTranslateY))
                _boothPreviewTranslateY = Math.Max(minY, Math.Min(maxY, _boothPreviewTranslateY));
            else
                _boothPreviewTranslateY = 0;
        }
    }
}
