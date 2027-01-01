using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace Ink_Canvas.Ink.Gpu
{
    internal enum GpuVideoPixelFormat
    {
        Unknown,
        Bgrx32,
        Yuy2
    }

    /// <summary>
    /// 16-byte GPU point matching GpuInkCommon.hlsli InkPoint.
    /// RoundCapsule: Pos=(dipX,dipY), R1=dipRadius, R2=0.
    /// RectNibSweep: Pos=(dipX,dipY), R1=dipHalfWidth, R2=dipHalfHeight.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuInkPoint
    {
        public float X;
        public float Y;
        public float R1;
        public float R2;

        public GpuInkPoint(float x, float y, float r1, float r2 = 0f)
        {
            X = x;
            Y = y;
            R1 = r1;
            R2 = r2;
        }
    }

    /// <summary>
    /// 16-byte persistent scene segment descriptor matching GpuInkCommon.hlsli SceneSeg.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuSceneSegment
    {
        public uint I0;
        public uint I1;
        public uint PackedColor;
        public uint Pad;

        public GpuSceneSegment(uint i0, uint i1, uint packedColor, uint pad = 0)
        {
            I0 = i0;
            I1 = i1;
            PackedColor = packedColor;
            Pad = pad;
        }
    }

    /// <summary>
    /// 80-byte constant buffer matching GpuInkCommon.hlsli InkDrawConstants.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct GpuInkDrawConstants
    {
        public float ScreenWidth;
        public float ScreenHeight;
        public uint Mode;
        public uint BufferOffset;
        public Vector4 Color;
        public Vector4 ViewTransform;  // (m11, m22, offsetX, offsetY)
        public Vector4 RectBounds;     // (minX, minY, maxX, maxY)
        public Vector4 ViewTransform2; // (m21, m12, 0, 0)
    }

    internal enum GpuStrokeKind : byte
    {
        RoundCapsule = 0,
        RectNib = 1,
        D2DFallback = 2
    }

    /// <summary>
    /// Cached GPU representation of a single WPF <see cref="Stroke"/>.
    /// Avoids calling WPF's expensive <c>Stroke.GetGeometry()</c> and <c>Stroke.GetBounds()</c>
    /// during rendering and dirty-rect culling.
    /// </summary>
    internal sealed class GpuStrokeCacheEntry
    {
        public GpuStrokeKind Kind;
        public GpuInkPoint[] Points;
        public Rect DipBounds;
        public Color Color;
        public float Opacity;
        public bool IsErase;
        public float OpacityMultiplier = 1f;
        public bool IsDirty;
        // Non-axis-aligned rectangular nibs are stored in a frame rotated by -angle;
        // the renderer applies the matching +angle to the transform used for this stroke.
        public bool HasLocalNibRotation;
        public float LocalNibCos = 1f;
        public float LocalNibSin;
        public int PointCountOverride;

        public int PointCount => PointCountOverride > 0
            ? PointCountOverride
            : (Points?.Length ?? 0);
        public float EffectiveOpacity => IsErase
            ? Math.Clamp(Opacity, 0f, 1f)
            : Math.Clamp(Opacity * OpacityMultiplier, 0f, 1f);
        public int SegmentCount => PointCount >= 2 ? PointCount - 1 : 0;
        public bool IsEmpty => Kind != GpuStrokeKind.D2DFallback
            ? (Points == null || PointCount < 2 || EffectiveOpacity <= 0f)
            : (DipBounds.IsEmpty || EffectiveOpacity <= 0f);

        public static GpuStrokeCacheEntry Build(Stroke stroke, bool realtimeRawPoints = false)
        {
            var entry = new GpuStrokeCacheEntry();
            if (stroke == null)
            {
                entry.DipBounds = Rect.Empty;
                return entry;
            }

            DrawingAttributes da = stroke.DrawingAttributes;
            if (da == null)
            {
                entry.DipBounds = Rect.Empty;
                return entry;
            }

            bool isErase = UInkConversion.IsLogicalEraser(stroke);
            entry.IsErase = isErase;
            entry.Color = da.Color;
            entry.Opacity = isErase ? 1f : ResolveOpacity(stroke, da);

            if (stroke is FilledGlyphStroke glyph)
            {
                entry.Kind = GpuStrokeKind.D2DFallback;
                entry.DipBounds = glyph.GlyphGeometry != null ? glyph.GlyphGeometry.Bounds : Rect.Empty;
                return entry;
            }

            if (stroke.GetType() != typeof(Stroke))
            {
                entry.Kind = GpuStrokeKind.D2DFallback;
                entry.DipBounds = stroke.GetBounds();
                return entry;
            }

            StylusPointCollection pts = !realtimeRawPoints && da.FitToCurve
                ? stroke.GetBezierStylusPoints()
                : stroke.StylusPoints;
            if (pts == null || pts.Count == 0)
            {
                entry.DipBounds = Rect.Empty;
                return entry;
            }

            Matrix t = da.StylusTipTransform;
            double w = da.Width;
            double h = da.Height;
            if (!double.IsFinite(w) || !double.IsFinite(h) || w <= 0 || h <= 0
                || !double.IsFinite(t.M11) || !double.IsFinite(t.M12)
                || !double.IsFinite(t.M21) || !double.IsFinite(t.M22))
            {
                entry.DipBounds = Rect.Empty;
                return entry;
            }
            double wx = w * t.M11, hx = h * t.M21;
            double wy = w * t.M12, hy = h * t.M22;
            bool ignorePressure = da.IgnorePressure;

            if (da.StylusTip == StylusTip.Rectangle)
            {
                bool axisAligned = (Math.Abs(t.M12) < 1e-5 && Math.Abs(t.M21) < 1e-5)
                    || (Math.Abs(t.M11) < 1e-5 && Math.Abs(t.M22) < 1e-5);
                double halfW;
                double halfH;
                double nibCos = 1.0;
                double nibSin = 0.0;
                bool rotatedNib = false;
                if (axisAligned)
                {
                    halfW = (Math.Abs(wx) + Math.Abs(hx)) * 0.5;
                    halfH = (Math.Abs(wy) + Math.Abs(hy)) * 0.5;
                }
                else
                {
                    double col1Len = Math.Sqrt(t.M11 * t.M11 + t.M12 * t.M12);
                    double col2Len = Math.Sqrt(t.M21 * t.M21 + t.M22 * t.M22);
                    double colDot = t.M11 * t.M21 + t.M12 * t.M22;
                    bool orthogonal = col1Len > 1e-8 && col2Len > 1e-8
                        && Math.Abs(colDot) <= 1e-4 * col1Len * col2Len;
                    if (!orthogonal)
                    {
                        entry.Kind = GpuStrokeKind.D2DFallback;
                        entry.DipBounds = stroke.GetBounds();
                        return entry;
                    }

                    double angle = Math.Atan2(t.M12, t.M11);
                    nibCos = Math.Cos(angle);
                    nibSin = Math.Sin(angle);
                    // A rectangular nib is symmetric under a 180-degree turn.
                    if (nibCos < 0)
                    {
                        nibCos = -nibCos;
                        nibSin = -nibSin;
                    }
                    halfW = w * col1Len * 0.5;
                    halfH = h * col2Len * 0.5;
                    rotatedNib = true;
                }

                int count = pts.Count;
                int outCount = count == 1 ? 2 : count;
                var gpuPts = new GpuInkPoint[outCount];
                int validCount = 0;
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
                double absNibCos = Math.Abs(nibCos);
                double absNibSin = Math.Abs(nibSin);

                for (int i = 0; i < count; i++)
                {
                    var p = pts[i];
                    double x = p.X;
                    double y = p.Y;
                    if (!double.IsFinite(x) || !double.IsFinite(y))
                        continue;
                    float pf = float.IsFinite(p.PressureFactor) ? Math.Clamp(p.PressureFactor, 0f, 1f) : 0.5f;
                    double q = ignorePressure ? 1.0 : 0.25 + 1.5 * pf;
                    double rx = halfW * q;
                    double ry = halfH * q;
                    double storedX = rotatedNib ? x * nibCos + y * nibSin : x;
                    double storedY = rotatedNib ? -x * nibSin + y * nibCos : y;
                    if (!double.IsFinite(storedX) || !double.IsFinite(storedY)
                        || !double.IsFinite(rx) || !double.IsFinite(ry))
                        continue;
                    gpuPts[validCount++] = new GpuInkPoint((float)storedX, (float)storedY, (float)rx, (float)ry);

                    double extentX = rotatedNib ? rx * absNibCos + ry * absNibSin : rx;
                    double extentY = rotatedNib ? rx * absNibSin + ry * absNibCos : ry;
                    if (x - extentX < minX) minX = x - extentX;
                    if (y - extentY < minY) minY = y - extentY;
                    if (x + extentX > maxX) maxX = x + extentX;
                    if (y + extentY > maxY) maxY = y + extentY;
                }

                if (validCount == 0)
                {
                    entry.DipBounds = Rect.Empty;
                    return entry;
                }
                if (validCount == 1)
                {
                    gpuPts[1] = gpuPts[0];
                    validCount = 2;
                }
                if (validCount != gpuPts.Length)
                    Array.Resize(ref gpuPts, validCount);

                entry.Kind = GpuStrokeKind.RectNib;
                entry.Points = gpuPts;
                entry.HasLocalNibRotation = rotatedNib;
                entry.LocalNibCos = (float)nibCos;
                entry.LocalNibSin = (float)nibSin;
                entry.DipBounds = BuildRect(minX, minY, maxX, maxY);
                return entry;
            }
            else
            {
                double lenSq1 = wx * wx + hx * hx;
                double lenSq2 = wy * wy + hy * hy;
                double maxLenSq = Math.Max(lenSq1, lenSq2);
                double dot = wx * wy + hx * hy;
                bool nearlyCircular = maxLenSq <= 0 ||
                    (Math.Abs(lenSq1 - lenSq2) <= 0.05 * maxLenSq && Math.Abs(dot) <= 0.05 * maxLenSq);

                if (!nearlyCircular)
                {
                    entry.Kind = GpuStrokeKind.D2DFallback;
                    entry.DipBounds = stroke.GetBounds();
                    return entry;
                }

                double diameter = Math.Sqrt(w * h * Math.Abs(t.Determinant));
                if (!double.IsFinite(diameter) || diameter <= 0)
                {
                    entry.DipBounds = Rect.Empty;
                    return entry;
                }
                double halfD = diameter * 0.5;

                int count = pts.Count;
                int outCount = count == 1 ? 2 : count;
                var gpuPts = new GpuInkPoint[outCount];
                int validCount = 0;
                double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
                double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

                for (int i = 0; i < count; i++)
                {
                    var p = pts[i];
                    if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
                        continue;
                    float pf = float.IsFinite(p.PressureFactor) ? Math.Clamp(p.PressureFactor, 0f, 1f) : 0.5f;
                    double q = ignorePressure ? 1.0 : 0.25 + 1.5 * pf;
                    float r = (float)(halfD * q);
                    float x = (float)p.X;
                    float y = (float)p.Y;
                    if (!float.IsFinite(x) || !float.IsFinite(y) || !float.IsFinite(r))
                        continue;
                    gpuPts[validCount++] = new GpuInkPoint(x, y, r, 0f);

                    if (x - r < minX) minX = x - r;
                    if (y - r < minY) minY = y - r;
                    if (x + r > maxX) maxX = x + r;
                    if (y + r > maxY) maxY = y + r;
                }

                if (validCount == 0)
                {
                    entry.DipBounds = Rect.Empty;
                    return entry;
                }
                if (validCount == 1)
                {
                    gpuPts[1] = gpuPts[0];
                    validCount = 2;
                }
                if (validCount != gpuPts.Length)
                    Array.Resize(ref gpuPts, validCount);

                entry.Kind = GpuStrokeKind.RoundCapsule;
                entry.Points = gpuPts;
                entry.DipBounds = BuildRect(minX, minY, maxX, maxY);
                return entry;
            }
        }

        private static float ResolveOpacity(Stroke stroke, DrawingAttributes da)
        {
            if (stroke.ContainsPropertyData(UInkConversion.ImportedOpacityGuid) &&
                stroke.GetPropertyData(UInkConversion.ImportedOpacityGuid) is float imported &&
                float.IsFinite(imported))
            {
                return Math.Clamp(imported, 0f, 1f);
            }

            if (da.IsHighlighter)
                return da.Color.A < 255 ? da.Color.A / 255f : 0.5f;

            return da.Color.A / 255f;
        }

        private static Rect BuildRect(double minX, double minY, double maxX, double maxY)
        {
            if (!double.IsFinite(minX) || !double.IsFinite(minY) ||
                !double.IsFinite(maxX) || !double.IsFinite(maxY) ||
                maxX < minX || maxY < minY)
                return Rect.Empty;
            return new Rect(minX, minY, Math.Max(0, maxX - minX), Math.Max(0, maxY - minY));
        }

        /// <summary>
        /// Incrementally appends new realtime <see cref="StylusPoint"/> samples for an active
        /// live stroke without reallocating or rebuilding points 0..N on every input packet.
        /// Falls back to a full build on first sighting, attribute changes, or point shrink.
        /// </summary>
        internal static GpuLiveStrokeRenderItem UpdateRealtime(
            Stroke stroke,
            ref GpuLiveStrokeCacheState state)
        {
            if (stroke == null || stroke.DrawingAttributes == null || stroke.StylusPoints == null
                || stroke.StylusPoints.Count == 0)
            {
                state = null;
                return default;
            }

            DrawingAttributes da = stroke.DrawingAttributes;
            StylusPointCollection pts = stroke.StylusPoints;
            int sourceCount = pts.Count;
            bool isErase = UInkConversion.IsLogicalEraser(stroke);
            float opacity = isErase ? 1f : ResolveOpacity(stroke, da);
            Matrix tipTransform = da.StylusTipTransform;

            if (state != null
                && ReferenceEquals(state.Stroke, stroke)
                && ReferenceEquals(state.StylusPoints, pts)
                && state.Entry != null
                && state.Entry.Kind != GpuStrokeKind.D2DFallback
                && sourceCount >= state.SourcePointCount
                && state.SourcePointCount > 0
                && state.MatchesAnchorSamples(pts)
                && state.IsErase == isErase
                && state.Color == da.Color
                && Math.Abs(state.Opacity - opacity) <= 1e-5f
                && state.Width == da.Width
                && state.Height == da.Height
                && state.IgnorePressure == da.IgnorePressure
                && state.StylusTip == da.StylusTip
                && state.IsHighlighter == da.IsHighlighter
                && state.StylusTipTransform == tipTransform)
            {
                if (sourceCount == state.SourcePointCount)
                {
                    return new GpuLiveStrokeRenderItem(
                        stroke,
                        state.Entry,
                        fullRebuild: false,
                        replacedSyntheticTail: false,
                        deltaDipBounds: Rect.Empty);
                }

                return AppendRealtimePoints(stroke, pts, state);
            }

            GpuStrokeCacheEntry rebuilt = Build(stroke, realtimeRawPoints: true);
            if (rebuilt == null || rebuilt.IsEmpty || rebuilt.Kind == GpuStrokeKind.D2DFallback)
            {
                state = null;
                return new GpuLiveStrokeRenderItem(
                    stroke,
                    rebuilt,
                    fullRebuild: true,
                    replacedSyntheticTail: false,
                    deltaDipBounds: rebuilt?.DipBounds ?? Rect.Empty);
            }

            int validCount = rebuilt.Points.Length;
            int capacity = Math.Max(64, NextPowerOfTwo(validCount));
            if (capacity > rebuilt.Points.Length)
            {
                var grown = new GpuInkPoint[capacity];
                Array.Copy(rebuilt.Points, grown, validCount);
                rebuilt.Points = grown;
                rebuilt.PointCountOverride = validCount;
            }
            else
            {
                rebuilt.PointCountOverride = validCount;
            }

            state = CreateLiveCacheState(
                stroke,
                rebuilt,
                da,
                isErase,
                opacity,
                sourceCount,
                validCount,
                pts);

            return new GpuLiveStrokeRenderItem(
                stroke,
                rebuilt,
                fullRebuild: true,
                replacedSyntheticTail: false,
                deltaDipBounds: rebuilt.DipBounds);
        }

        private static GpuLiveStrokeCacheState CreateLiveCacheState(
            Stroke stroke,
            GpuStrokeCacheEntry entry,
            DrawingAttributes da,
            bool isErase,
            float opacity,
            int sourceCount,
            int validCount,
            StylusPointCollection pts)
        {
            Matrix t = da.StylusTipTransform;
            double w = da.Width;
            double h = da.Height;
            double wx = w * t.M11, hx = h * t.M21;
            double wy = w * t.M12, hy = h * t.M22;

            double halfW = 0, halfH = 0, halfD = 0;
            bool rotatedNib = entry.HasLocalNibRotation;
            double nibCos = entry.LocalNibCos;
            double nibSin = entry.LocalNibSin;
            if (entry.Kind == GpuStrokeKind.RectNib)
            {
                if (rotatedNib)
                {
                    double col1Len = Math.Sqrt(t.M11 * t.M11 + t.M12 * t.M12);
                    double col2Len = Math.Sqrt(t.M21 * t.M21 + t.M22 * t.M22);
                    halfW = w * col1Len * 0.5;
                    halfH = h * col2Len * 0.5;
                }
                else
                {
                    halfW = (Math.Abs(wx) + Math.Abs(hx)) * 0.5;
                    halfH = (Math.Abs(wy) + Math.Abs(hy)) * 0.5;
                }
            }
            else
            {
                double diameter = Math.Sqrt(w * h * Math.Abs(t.Determinant));
                halfD = diameter * 0.5;
            }

            // Determine whether Build synthesized a duplicate 2nd point from a single finite input.
            int finiteInputCount = 0;
            double lastDipX = 0, lastDipY = 0, lastExtX = 0, lastExtY = 0;
            bool hasLastDip = false;
            double absNibCos = Math.Abs(nibCos);
            double absNibSin = Math.Abs(nibSin);
            for (int i = sourceCount - 1; i >= 0; i--)
            {
                var p = pts[i];
                if (!double.IsFinite(p.X) || !double.IsFinite(p.Y))
                    continue;
                finiteInputCount++;
                if (!hasLastDip)
                {
                    float pf = float.IsFinite(p.PressureFactor) ? Math.Clamp(p.PressureFactor, 0f, 1f) : 0.5f;
                    double q = da.IgnorePressure ? 1.0 : 0.25 + 1.5 * pf;
                    lastDipX = p.X;
                    lastDipY = p.Y;
                    if (entry.Kind == GpuStrokeKind.RectNib)
                    {
                        double rx = halfW * q;
                        double ry = halfH * q;
                        lastExtX = rotatedNib ? rx * absNibCos + ry * absNibSin : rx;
                        lastExtY = rotatedNib ? rx * absNibSin + ry * absNibCos : ry;
                    }
                    else
                    {
                        double r = halfD * q;
                        lastExtX = r;
                        lastExtY = r;
                    }
                    hasLastDip = true;
                }
                if (finiteInputCount >= 2)
                    break;
            }

            StylusPoint firstSrc = pts[0];
            StylusPoint lastSrc = pts[sourceCount - 1];
            return new GpuLiveStrokeCacheState
            {
                Stroke = stroke,
                StylusPoints = pts,
                Entry = entry,
                SourcePointCount = sourceCount,
                ValidPointCount = validCount,
                HasSyntheticTailDuplicate = finiteInputCount == 1 && validCount == 2,
                FirstSourceX = firstSrc.X,
                FirstSourceY = firstSrc.Y,
                FirstSourcePressure = firstSrc.PressureFactor,
                LastSourceX = lastSrc.X,
                LastSourceY = lastSrc.Y,
                LastSourcePressure = lastSrc.PressureFactor,
                IsErase = isErase,
                Color = da.Color,
                Opacity = opacity,
                Width = w,
                Height = h,
                IgnorePressure = da.IgnorePressure,
                StylusTip = da.StylusTip,
                IsHighlighter = da.IsHighlighter,
                StylusTipTransform = t,
                HalfW = halfW,
                HalfH = halfH,
                HalfD = halfD,
                RotatedNib = rotatedNib,
                NibCos = nibCos,
                NibSin = nibSin,
                LastValidDipX = lastDipX,
                LastValidDipY = lastDipY,
                LastValidExtentX = lastExtX,
                LastValidExtentY = lastExtY,
                HasLastValidDip = hasLastDip
            };
        }

        private static GpuLiveStrokeRenderItem AppendRealtimePoints(
            Stroke stroke,
            StylusPointCollection pts,
            GpuLiveStrokeCacheState state)
        {
            GpuStrokeCacheEntry entry = state.Entry;
            int startSourceIndex = state.SourcePointCount;
            int sourceCount = pts.Count;
            int addCapacity = sourceCount - startSourceIndex;
            int needed = state.ValidPointCount + addCapacity;
            if (needed > entry.Points.Length)
            {
                int newLen = Math.Max(entry.Points.Length * 2, NextPowerOfTwo(needed));
                var grown = new GpuInkPoint[newLen];
                Array.Copy(entry.Points, grown, state.ValidPointCount);
                entry.Points = grown;
            }

            double minX = state.HasLastValidDip ? state.LastValidDipX - state.LastValidExtentX : double.PositiveInfinity;
            double minY = state.HasLastValidDip ? state.LastValidDipY - state.LastValidExtentY : double.PositiveInfinity;
            double maxX = state.HasLastValidDip ? state.LastValidDipX + state.LastValidExtentX : double.NegativeInfinity;
            double maxY = state.HasLastValidDip ? state.LastValidDipY + state.LastValidExtentY : double.NegativeInfinity;

            bool replacedSyntheticTail = false;
            int validCount = state.ValidPointCount;
            bool appendedAny = false;
            bool isRect = entry.Kind == GpuStrokeKind.RectNib;
            bool rotatedNib = state.RotatedNib;
            double nibCos = state.NibCos;
            double nibSin = state.NibSin;
            double absNibCos = Math.Abs(nibCos);
            double absNibSin = Math.Abs(nibSin);

            for (int i = startSourceIndex; i < sourceCount; i++)
            {
                var p = pts[i];
                double x = p.X;
                double y = p.Y;
                if (!double.IsFinite(x) || !double.IsFinite(y))
                    continue;
                float pf = float.IsFinite(p.PressureFactor) ? Math.Clamp(p.PressureFactor, 0f, 1f) : 0.5f;
                double q = state.IgnorePressure ? 1.0 : 0.25 + 1.5 * pf;

                GpuInkPoint gpuPt;
                double extX;
                double extY;
                if (isRect)
                {
                    double rx = state.HalfW * q;
                    double ry = state.HalfH * q;
                    double storedX = rotatedNib ? x * nibCos + y * nibSin : x;
                    double storedY = rotatedNib ? -x * nibSin + y * nibCos : y;
                    if (!double.IsFinite(storedX) || !double.IsFinite(storedY)
                        || !double.IsFinite(rx) || !double.IsFinite(ry))
                        continue;
                    gpuPt = new GpuInkPoint((float)storedX, (float)storedY, (float)rx, (float)ry);
                    extX = rotatedNib ? rx * absNibCos + ry * absNibSin : rx;
                    extY = rotatedNib ? rx * absNibSin + ry * absNibCos : ry;
                }
                else
                {
                    float r = (float)(state.HalfD * q);
                    float fx = (float)x;
                    float fy = (float)y;
                    if (!float.IsFinite(fx) || !float.IsFinite(fy) || !float.IsFinite(r))
                        continue;
                    gpuPt = new GpuInkPoint(fx, fy, r, 0f);
                    extX = r;
                    extY = r;
                }

                if (state.HasSyntheticTailDuplicate && validCount == 2)
                {
                    entry.Points[1] = gpuPt;
                    state.HasSyntheticTailDuplicate = false;
                    replacedSyntheticTail = true;
                }
                else
                {
                    entry.Points[validCount++] = gpuPt;
                }

                if (x - extX < minX) minX = x - extX;
                if (y - extY < minY) minY = y - extY;
                if (x + extX > maxX) maxX = x + extX;
                if (y + extY > maxY) maxY = y + extY;
                state.LastValidDipX = x;
                state.LastValidDipY = y;
                state.LastValidExtentX = extX;
                state.LastValidExtentY = extY;
                state.HasLastValidDip = true;
                appendedAny = true;
            }

            state.SourcePointCount = sourceCount;
            state.ValidPointCount = validCount;
            StylusPoint lastSrc = pts[sourceCount - 1];
            state.LastSourceX = lastSrc.X;
            state.LastSourceY = lastSrc.Y;
            state.LastSourcePressure = lastSrc.PressureFactor;
            entry.PointCountOverride = validCount;

            Rect deltaBounds = appendedAny ? BuildRect(minX, minY, maxX, maxY) : Rect.Empty;
            if (!deltaBounds.IsEmpty)
            {
                entry.DipBounds = entry.DipBounds.IsEmpty
                    ? deltaBounds
                    : Rect.Union(entry.DipBounds, deltaBounds);
            }

            return new GpuLiveStrokeRenderItem(
                stroke,
                entry,
                fullRebuild: false,
                replacedSyntheticTail: replacedSyntheticTail,
                deltaDipBounds: deltaBounds);
        }

        private static int NextPowerOfTwo(int value)
        {
            if (value <= 64) return 64;
            int n = value - 1;
            n |= n >> 1;
            n |= n >> 2;
            n |= n >> 4;
            n |= n >> 8;
            n |= n >> 16;
            return n < int.MaxValue ? n + 1 : value;
        }
    }

    internal sealed class GpuLiveStrokeCacheState
    {
        public Stroke Stroke;
        public StylusPointCollection StylusPoints;
        public GpuStrokeCacheEntry Entry;
        public int SourcePointCount;
        public int ValidPointCount;
        public bool HasSyntheticTailDuplicate;
        public double FirstSourceX;
        public double FirstSourceY;
        public float FirstSourcePressure;
        public double LastSourceX;
        public double LastSourceY;
        public float LastSourcePressure;
        public bool IsErase;
        public Color Color;
        public float Opacity;
        public double Width;
        public double Height;
        public bool IgnorePressure;
        public StylusTip StylusTip;
        public bool IsHighlighter;
        public Matrix StylusTipTransform;
        public double HalfW;
        public double HalfH;
        public double HalfD;
        public bool RotatedNib;
        public double NibCos;
        public double NibSin;
        public double LastValidDipX;
        public double LastValidDipY;
        public double LastValidExtentX;
        public double LastValidExtentY;
        public bool HasLastValidDip;

        public bool MatchesAnchorSamples(StylusPointCollection pts)
        {
            if (pts == null || SourcePointCount <= 0 || pts.Count < SourcePointCount)
                return false;
            StylusPoint first = pts[0];
            StylusPoint prevLast = pts[SourcePointCount - 1];
            return first.X == FirstSourceX
                && first.Y == FirstSourceY
                && first.PressureFactor == FirstSourcePressure
                && prevLast.X == LastSourceX
                && prevLast.Y == LastSourceY
                && prevLast.PressureFactor == LastSourcePressure;
        }
    }

    internal readonly struct GpuLiveStrokeRenderItem
    {
        public readonly Stroke Stroke;
        public readonly GpuStrokeCacheEntry Entry;
        public readonly bool FullRebuild;
        public readonly bool ReplacedSyntheticTail;
        public readonly Rect DeltaDipBounds;

        public GpuLiveStrokeRenderItem(
            Stroke stroke,
            GpuStrokeCacheEntry entry,
            bool fullRebuild,
            bool replacedSyntheticTail,
            Rect deltaDipBounds)
        {
            Stroke = stroke;
            Entry = entry;
            FullRebuild = fullRebuild;
            ReplacedSyntheticTail = replacedSyntheticTail;
            DeltaDipBounds = deltaDipBounds;
        }
    }

    /// <summary>
    /// One-shot action coupled to a DirectComposition commit. The WinRT wet overlay and the
    /// D3D11 dry swap-chain share the same composition device in hosted mode, so hiding the
    /// wet visual and binding the new dry frame can be committed atomically.
    /// </summary>
    internal sealed class GpuDCompHandoffTransaction
    {
        private const int Pending = 0;
        private const int Committed = 1;
        private const int Failed = 2;

        private readonly Action _beforeCommit;
        private readonly Action _rollback;
        private readonly Action _afterCommit;
        private int _state;
        private bool _prepared;

        internal GpuDCompHandoffTransaction(
            Action beforeCommit,
            Action rollback,
            Action afterCommit = null)
        {
            _beforeCommit = beforeCommit ?? throw new ArgumentNullException(nameof(beforeCommit));
            _rollback = rollback ?? throw new ArgumentNullException(nameof(rollback));
            _afterCommit = afterCommit;
        }

        internal bool IsCommitted => Volatile.Read(ref _state) == Committed;
        internal bool IsPending => Volatile.Read(ref _state) == Pending;

        internal void PrepareForCommit()
        {
            if (!IsPending)
                throw new InvalidOperationException("DirectComposition handoff is no longer pending.");

            // Mark prepared before invoking user code so a partially applied visual mutation is
            // always rolled back if the callback or Commit fails.
            _prepared = true;
            _beforeCommit();
        }

        internal void MarkCommitted()
        {
            if (Interlocked.CompareExchange(ref _state, Committed, Pending) != Pending)
                return;
            _prepared = false;
            try { _afterCommit?.Invoke(); }
            catch { /* visual state is already committed; never turn success into failure */ }
        }

        internal void Cancel()
        {
            if (Interlocked.CompareExchange(ref _state, Failed, Pending) != Pending)
                return;
            if (!_prepared)
                return;
            _prepared = false;
            try { _rollback(); }
            catch { /* best-effort restore before presenter fallback */ }
        }
    }
}
