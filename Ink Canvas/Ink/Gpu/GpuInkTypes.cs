using System;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace Ink_Canvas.Ink.Gpu
{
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

        public float EffectiveOpacity => IsErase
            ? Math.Clamp(Opacity, 0f, 1f)
            : Math.Clamp(Opacity * OpacityMultiplier, 0f, 1f);
        public int SegmentCount => Points != null && Points.Length >= 2 ? Points.Length - 1 : 0;
        public bool IsEmpty => Kind != GpuStrokeKind.D2DFallback
            ? (Points == null || Points.Length < 2 || EffectiveOpacity <= 0f)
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
    }
}
