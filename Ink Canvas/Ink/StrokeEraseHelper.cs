using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;

namespace Ink_Canvas.Ink
{
    /// <summary>
    /// Single pointer sample along an area/palm/UInk eraser path in DIP coordinates.
    /// </summary>
    internal readonly struct EraserSample
    {
        public readonly Point Point;
        public readonly double Width;
        public readonly double Height;

        public EraserSample(Point point, double width, double height)
        {
            Point = point;
            Width = width;
            Height = height;
        }
    }

    internal sealed class StrokeEraseResult
    {
        public StrokeCollection Replaced { get; } = new StrokeCollection();
        public StrokeCollection Added { get; } = new StrokeCollection();
        public List<(Stroke Original, StrokeCollection Fragments)> Replacements { get; } = new();
        public bool HasChanges => Replaced.Count > 0;
    }

    /// <summary>
    /// Shared geometry helpers for live GPU transparent-overlay erasing and exact
    /// vector stroke truncation / 2D boolean geometry clipping on commit or UInk 1.1
    /// <c>Erase</c> import.
    /// </summary>
    internal static class StrokeEraseHelper
    {
        private const double SizeRunToleranceDip = 0.5;
        private const double MinShapeDip = 0.5;
        private const double MaxShapeDip = 100_000.0;
        private const double ThinStroke2DThresholdDip = 10.0;
        private const double GeometryToleranceDip = 0.25;
        private const double MinIslandAreaDipSq = 0.5;

        /// <summary>
        /// Builds one or more GPU-compatible logical eraser strokes from raw pointer samples.
        /// Constant-size drags emit a single stroke; dynamic-size drags (such as palm erase)
        /// split into overlapping sub-strokes whenever dimensions change so coverage stays gapless.
        /// </summary>
        internal static List<Stroke> BuildLiveEraserStrokes(IReadOnlyList<EraserSample> samples, bool isCircle)
        {
            var result = new List<Stroke>();
            if (samples == null || samples.Count == 0)
                return result;

            var runs = SplitIntoSizeRuns(samples, isCircle);
            for (int r = 0; r < runs.Count; r++)
            {
                var stroke = BuildEraserStrokeForRun(runs[r], isCircle, markLogicalEraser: true);
                if (stroke != null)
                    result.Add(stroke);
            }
            return result;
        }

        /// <summary>
        /// Applies an area eraser trajectory onto <paramref name="targetStrokes"/>:
        /// <list type="bullet">
        /// <item>Thick strokes (&gt; 6 DIP), all highlighters / rectangular-nib strokes, and
        /// existing <see cref="FilledGlyphStroke"/> instances use true 2D boolean subtraction
        /// (<see cref="GeometryCombineMode.Exclude"/>) with topological island splitting so
        /// erasing only the center or an edge removes strictly the erased 2D area without
        /// wiping out untouched surrounding width, matching live GPU Destination-Out pixel-for-pixel.</item>
        /// <item>Thin circular pen strokes (&lt;= 6 DIP) use simplified-path 1D spine truncation
        /// so dense handwriting stays compact and GPU-batchable.</item>
        /// </list>
        /// Preserves Z-order, frozen strokes, and UInk pen metadata.
        /// </summary>
        internal static StrokeEraseResult ApplyAreaErase(
            StrokeCollection targetStrokes,
            IReadOnlyList<EraserSample> samples,
            bool isCircle,
            Guid? frozenPropertyGuid = null)
        {
            var result = new StrokeEraseResult();
            if (targetStrokes == null || targetStrokes.Count == 0 || samples == null || samples.Count == 0)
                return result;

            var runs = SplitIntoSizeRuns(samples, isCircle);
            if (runs.Count == 0)
                return result;

            Rect totalBounds = Rect.Empty;
            double minEraserDim = double.PositiveInfinity;
            var runShapes = new StylusShape[runs.Count];
            for (int r = 0; r < runs.Count; r++)
            {
                var run = runs[r];
                double w = ClampDimension(run.Width);
                double h = ClampDimension(run.Height);
                double minDim = Math.Min(w, h);
                minEraserDim = Math.Min(minEraserDim, minDim);

                // Simplify dense 120-240Hz eraser paths before geometric clipping / WPF GetEraseResult
                // so lift-time commits take < 1ms instead of running O(M * K) over hundreds of collinear points.
                double rdpTol = Math.Clamp(minDim * 0.03, 0.35, 1.25);
                if (run.Points.Count > 3)
                {
                    var simplified = SimplifyPolyline(run.Points, rdpTol);
                    run.Points.Clear();
                    run.Points.AddRange(simplified);
                }

                runShapes[r] = isCircle
                    ? new EllipseStylusShape(w, h)
                    : new RectangleStylusShape(w, h);
                totalBounds.Union(run.Bounds);
            }
            if (totalBounds.IsEmpty)
                return result;

            Geometry lazyEraserGeometry = null;
            bool eraserGeometryBuilt = false;

            var snapshot = new Stroke[targetStrokes.Count];
            targetStrokes.CopyTo(snapshot, 0);

            for (int i = 0; i < snapshot.Length; i++)
            {
                Stroke stroke = snapshot[i];
                if (stroke == null || UInkConversion.IsLogicalEraser(stroke))
                    continue;
                if (frozenPropertyGuid.HasValue && stroke.ContainsPropertyData(frozenPropertyGuid.Value))
                    continue;

                Rect strokeBounds;
                try { strokeBounds = stroke.GetBounds(); }
                catch { continue; }
                if (strokeBounds.IsEmpty || !totalBounds.IntersectsWith(strokeBounds))
                    continue;

                // Fast per-segment AABB rejection: diagonal sweeps have huge totalBounds,
                // so check whether any individual eraser segment actually comes near this stroke.
                if (!AnyRunSegmentIntersectsBounds(runs, strokeBounds))
                    continue;

                if (ShouldUse2DGeometryClip(stroke, minEraserDim))
                {
                    if (!eraserGeometryBuilt)
                    {
                        lazyEraserGeometry = BuildEraserSweepGeometry(runs, isCircle);
                        eraserGeometryBuilt = true;
                    }
                    if (lazyEraserGeometry != null
                        && TryApply2DGeometryErase(stroke, lazyEraserGeometry, out var clippedFragments, out bool changed2D))
                    {
                        if (!changed2D)
                            continue;

                        var surviving2D = new StrokeCollection();
                        for (int f = 0; f < clippedFragments.Count; f++)
                        {
                            surviving2D.Add(clippedFragments[f]);
                            result.Added.Add(clippedFragments[f]);
                        }
                        result.Replaced.Add(stroke);
                        result.Replacements.Add((stroke, surviving2D));
                        continue;
                    }
                }

                // Thin circular pen fast path: exact 1D spine truncation on simplified eraser runs.
                var fragments = new List<Stroke> { stroke };
                bool changed = false;

                for (int r = 0; r < runs.Count && fragments.Count > 0; r++)
                {
                    var run = runs[r];
                    StylusShape shape = runShapes[r];
                    List<Stroke> next = null;

                    for (int f = 0; f < fragments.Count; f++)
                    {
                        Stroke frag = fragments[f];
                        Rect fragBounds;
                        try { fragBounds = frag.GetBounds(); }
                        catch
                        {
                            next?.Add(frag);
                            continue;
                        }
                        if (fragBounds.IsEmpty || !RunSegmentsIntersectBounds(run, fragBounds))
                        {
                            next?.Add(frag);
                            continue;
                        }

                        bool hit;
                        try { hit = frag.HitTest(run.Points, shape); }
                        catch { hit = false; }

                        if (!hit)
                        {
                            next?.Add(frag);
                            continue;
                        }

                        if (next == null)
                        {
                            next = new List<Stroke>(fragments.Count + 2);
                            for (int prev = 0; prev < f; prev++)
                                next.Add(fragments[prev]);
                        }

                        StrokeCollection cut;
                        try { cut = frag.GetEraseResult(run.Points, shape); }
                        catch
                        {
                            next.Add(frag);
                            continue;
                        }

                        changed = true;
                        for (int c = 0; c < cut.Count; c++)
                        {
                            Stroke piece = cut[c];
                            PropagateMetadata(stroke, piece);
                            next.Add(piece);
                        }
                    }

                    if (next != null)
                        fragments = next;
                }

                if (!changed)
                    continue;

                var surviving = new StrokeCollection();
                for (int f = 0; f < fragments.Count; f++)
                {
                    surviving.Add(fragments[f]);
                    result.Added.Add(fragments[f]);
                }
                result.Replaced.Add(stroke);
                result.Replacements.Add((stroke, surviving));
            }

            if (!result.HasChanges)
                return result;

            // Commit replacements in exact Z-order.
            for (int i = 0; i < result.Replacements.Count; i++)
            {
                var (original, fragments) = result.Replacements[i];
                int index = targetStrokes.IndexOf(original);
                if (index < 0) continue;
                if (fragments.Count > 0)
                    targetStrokes.Replace(original, fragments);
                else
                    targetStrokes.RemoveAt(index);
            }

            return result;
        }

        private static bool ShouldUse2DGeometryClip(Stroke stroke, double minEraserDim)
        {
            if (stroke is FilledGlyphStroke)
                return true;
            var da = stroke.DrawingAttributes;
            if (da == null)
                return false;
            if (da.StylusTip == StylusTip.Rectangle
                || da.IsHighlighter
                || UInkConversion.IsLogicalHighlighter(stroke))
                return true;

            double maxDim = GetStrokeEffectiveMaxDimension(da);
            if (maxDim > ThinStroke2DThresholdDip)
                return true;
            if (double.IsFinite(minEraserDim) && minEraserDim > 0 && maxDim >= minEraserDim * 0.45)
                return true;
            return false;
        }

        private static double GetStrokeEffectiveMaxDimension(DrawingAttributes da)
        {
            double w = double.IsFinite(da.Width) ? da.Width : 0;
            double h = double.IsFinite(da.Height) ? da.Height : 0;
            Matrix t = da.StylusTipTransform;
            if (double.IsFinite(t.M11) && double.IsFinite(t.M12)
                && double.IsFinite(t.M21) && double.IsFinite(t.M22))
            {
                double col1 = Math.Sqrt(t.M11 * t.M11 + t.M12 * t.M12);
                double col2 = Math.Sqrt(t.M21 * t.M21 + t.M22 * t.M22);
                w *= col1;
                h *= col2;
            }
            return Math.Max(w, h);
        }

        private static Stroke BuildEraserStrokeForRun(SizeRun run, bool isCircle, bool markLogicalEraser)
        {
            if (run == null || run.Points.Count == 0)
                return null;

            double w = ClampDimension(run.Width);
            double h = ClampDimension(run.Height);
            if (isCircle)
            {
                double d = Math.Sqrt(w * h);
                w = d;
                h = d;
            }

            var sps = new StylusPointCollection(run.Points.Count);
            for (int i = 0; i < run.Points.Count; i++)
            {
                Point p = run.Points[i];
                if (IsValidStylusPoint(p))
                    sps.Add(new StylusPoint(p.X, p.Y, 0.5f));
            }
            if (sps.Count == 0)
                return null;

            var da = new DrawingAttributes
            {
                Color = Colors.Transparent,
                Width = Math.Clamp(w, DrawingAttributes.MinWidth, DrawingAttributes.MaxWidth),
                Height = Math.Clamp(h, DrawingAttributes.MinHeight, DrawingAttributes.MaxHeight),
                StylusTip = isCircle ? StylusTip.Ellipse : StylusTip.Rectangle,
                IgnorePressure = true,
                FitToCurve = false,
                IsHighlighter = false
            };

            var stroke = new Stroke(sps, da);
            if (markLogicalEraser)
                UInkConversion.SetLogicalEraser(stroke);
            return stroke;
        }

        private static Geometry BuildEraserSweepGeometry(List<SizeRun> runs, bool isCircle)
        {
            Geometry combined = null;
            for (int r = 0; r < runs.Count; r++)
            {
                Stroke eraserStroke = BuildEraserStrokeForRun(runs[r], isCircle, markLogicalEraser: false);
                if (eraserStroke == null) continue;
                Geometry runGeom;
                try { runGeom = eraserStroke.GetGeometry(); }
                catch { continue; }
                if (runGeom == null || runGeom.IsEmpty()) continue;

                if (combined == null)
                {
                    combined = runGeom;
                }
                else
                {
                    combined = Geometry.Combine(
                        combined,
                        runGeom,
                        GeometryCombineMode.Union,
                        Transform.Identity,
                        GeometryToleranceDip,
                        ToleranceType.Absolute);
                }
            }

            if (combined != null && combined.CanFreeze)
                combined.Freeze();
            return combined;
        }

        private static bool TryApply2DGeometryErase(
            Stroke stroke,
            Geometry eraserGeometry,
            out List<Stroke> fragments,
            out bool changed)
        {
            fragments = null;
            changed = false;

            Geometry strokeGeom;
            try
            {
                strokeGeom = stroke is FilledGlyphStroke glyph
                    ? glyph.GlyphGeometry
                    : stroke.GetGeometry();
            }
            catch
            {
                return false;
            }

            if (strokeGeom == null || strokeGeom.IsEmpty())
                return false;

            IntersectionDetail detail;
            try
            {
                detail = strokeGeom.FillContainsWithDetail(
                    eraserGeometry,
                    GeometryToleranceDip,
                    ToleranceType.Absolute);
            }
            catch
            {
                return false;
            }

            if (detail == IntersectionDetail.Empty)
            {
                // Eraser did not touch any filled pixel of this stroke; leave original Stroke untouched.
                return true;
            }

            if (detail == IntersectionDetail.FullyInside)
            {
                // Entire stroke lies inside the eraser sweep: delete completely without Geometry.Combine.
                fragments = new List<Stroke>(0);
                changed = true;
                return true;
            }

            PathGeometry diff;
            try
            {
                diff = Geometry.Combine(
                    strokeGeom,
                    eraserGeometry,
                    GeometryCombineMode.Exclude,
                    Transform.Identity,
                    GeometryToleranceDip,
                    ToleranceType.Absolute);
            }
            catch
            {
                return false;
            }

            if (diff == null || diff.IsEmpty())
            {
                fragments = new List<Stroke>(0);
                changed = true;
                return true;
            }

            PathGeometry flattened;
            try
            {
                flattened = diff.GetFlattenedPathGeometry(GeometryToleranceDip, ToleranceType.Absolute);
            }
            catch
            {
                return false;
            }

            var islands = SplitIntoConnectedIslands(flattened);
            fragments = new List<Stroke>(islands.Count);
            for (int i = 0; i < islands.Count; i++)
            {
                var clipped = FilledGlyphStroke.TryCreateClippedInk(islands[i], stroke);
                if (clipped != null)
                    fragments.Add(clipped);
            }
            changed = true;
            return true;
        }

        /// <summary>
        /// Splits a flattened boolean-difference <see cref="PathGeometry"/> into independent
        /// connected islands while keeping inner holes attached to their enclosing outer island.
        /// </summary>
        private static List<PathGeometry> SplitIntoConnectedIslands(PathGeometry flattened)
        {
            var result = new List<PathGeometry>();
            if (flattened == null || flattened.Figures.Count == 0)
                return result;

            var figureInfos = new List<(PathFigure Figure, PathGeometry Solo, Rect Bounds, double Area)>(flattened.Figures.Count);
            for (int i = 0; i < flattened.Figures.Count; i++)
            {
                PathFigure fig = flattened.Figures[i];
                if (fig == null || !fig.IsFilled || fig.Segments.Count == 0)
                    continue;

                var solo = new PathGeometry { FillRule = FillRule.Nonzero };
                solo.Figures.Add(fig.Clone());
                double area = Math.Abs(solo.GetArea(GeometryToleranceDip, ToleranceType.Absolute));
                if (!double.IsFinite(area) || area < MinIslandAreaDipSq)
                    continue;
                Rect bounds = solo.Bounds;
                if (bounds.IsEmpty)
                    continue;
                if (solo.CanFreeze) solo.Freeze();
                figureInfos.Add((fig, solo, bounds, area));
            }

            if (figureInfos.Count == 0)
                return result;

            if (figureInfos.Count == 1)
            {
                result.Add(figureInfos[0].Solo);
                return result;
            }

            // Sort largest-first so enclosing outer contours always precede their inner holes.
            figureInfos.Sort((a, b) => b.Area.CompareTo(a.Area));

            var islandRoots = new List<(int FigureIndex, PathGeometry Geometry)>();
            for (int i = 0; i < figureInfos.Count; i++)
            {
                Point samplePt = figureInfos[i].Figure.StartPoint;
                int depth = 0;
                int smallestParentRootIndex = -1;

                for (int j = 0; j < i; j++)
                {
                    if (!figureInfos[j].Bounds.Contains(samplePt))
                        continue;
                    if (figureInfos[j].Solo.FillContains(samplePt))
                        depth++;
                }

                if ((depth & 1) == 0)
                {
                    // Even nesting depth (0, 2, ...): independent outer island.
                    var island = new PathGeometry { FillRule = flattened.FillRule };
                    island.Figures.Add(figureInfos[i].Figure.Clone());
                    islandRoots.Add((i, island));
                }
                else
                {
                    // Odd nesting depth (1, 3, ...): inner hole belonging to the smallest enclosing island root.
                    double smallestArea = double.PositiveInfinity;
                    for (int r = 0; r < islandRoots.Count; r++)
                    {
                        int rootIdx = islandRoots[r].FigureIndex;
                        if (figureInfos[rootIdx].Area < smallestArea
                            && figureInfos[rootIdx].Bounds.Contains(samplePt)
                            && figureInfos[rootIdx].Solo.FillContains(samplePt))
                        {
                            smallestArea = figureInfos[rootIdx].Area;
                            smallestParentRootIndex = r;
                        }
                    }

                    if (smallestParentRootIndex >= 0)
                    {
                        islandRoots[smallestParentRootIndex].Geometry.Figures.Add(figureInfos[i].Figure.Clone());
                    }
                    else
                    {
                        // Defensive fallback if numerical precision prevented containment match.
                        var island = new PathGeometry { FillRule = flattened.FillRule };
                        island.Figures.Add(figureInfos[i].Figure.Clone());
                        islandRoots.Add((i, island));
                    }
                }
            }

            for (int r = 0; r < islandRoots.Count; r++)
            {
                PathGeometry island = islandRoots[r].Geometry;
                double area = Math.Abs(island.GetArea(GeometryToleranceDip, ToleranceType.Absolute));
                if (!double.IsFinite(area) || area < MinIslandAreaDipSq)
                    continue;
                if (island.CanFreeze) island.Freeze();
                result.Add(island);
            }

            if (result.Count > 1)
            {
                result.Sort((a, b) =>
                {
                    Rect ba = a.Bounds;
                    Rect bb = b.Bounds;
                    int cmp = ba.Left.CompareTo(bb.Left);
                    return cmp != 0 ? cmp : ba.Top.CompareTo(bb.Top);
                });
            }

            return result;
        }

        private static bool AnyRunSegmentIntersectsBounds(List<SizeRun> runs, Rect targetBounds)
        {
            for (int r = 0; r < runs.Count; r++)
            {
                if (RunSegmentsIntersectBounds(runs[r], targetBounds))
                    return true;
            }
            return false;
        }

        private static bool RunSegmentsIntersectBounds(SizeRun run, Rect targetBounds)
        {
            if (run.Bounds.IsEmpty || !run.Bounds.IntersectsWith(targetBounds))
                return false;

            var pts = run.Points;
            if (pts.Count == 0)
                return false;

            double padX = run.Width * 0.5 + 2.0;
            double padY = run.Height * 0.5 + 2.0;
            double tLeft = targetBounds.Left - padX;
            double tTop = targetBounds.Top - padY;
            double tRight = targetBounds.Right + padX;
            double tBottom = targetBounds.Bottom + padY;

            if (pts.Count == 1)
            {
                Point p = pts[0];
                return p.X >= tLeft && p.X <= tRight && p.Y >= tTop && p.Y <= tBottom;
            }

            for (int i = 0; i < pts.Count - 1; i++)
            {
                Point a = pts[i];
                Point b = pts[i + 1];
                double segMinX = a.X < b.X ? a.X : b.X;
                double segMaxX = a.X > b.X ? a.X : b.X;
                if (segMaxX < tLeft || segMinX > tRight)
                    continue;
                double segMinY = a.Y < b.Y ? a.Y : b.Y;
                double segMaxY = a.Y > b.Y ? a.Y : b.Y;
                if (segMaxY < tTop || segMinY > tBottom)
                    continue;
                return true;
            }
            return false;
        }

        private static List<Point> SimplifyPolyline(List<Point> points, double tolerance)
        {
            int n = points.Count;
            if (n <= 2) return new List<Point>(points);

            var keep = new bool[n];
            keep[0] = true;
            keep[n - 1] = true;
            double tolSq = tolerance * tolerance;

            var stack = new Stack<(int Start, int End)>();
            stack.Push((0, n - 1));
            while (stack.Count > 0)
            {
                var (start, end) = stack.Pop();
                if (end - start <= 1) continue;

                Point a = points[start];
                Point b = points[end];
                double dx = b.X - a.X;
                double dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;

                double maxDistSq = -1;
                int split = -1;
                for (int i = start + 1; i < end; i++)
                {
                    Point p = points[i];
                    double t = lenSq > 1e-12
                        ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0.0, 1.0)
                        : 0.0;
                    double px = a.X + dx * t;
                    double py = a.Y + dy * t;
                    double ex = p.X - px;
                    double ey = p.Y - py;
                    double distSq = ex * ex + ey * ey;
                    if (distSq > maxDistSq)
                    {
                        maxDistSq = distSq;
                        split = i;
                    }
                }

                if (split >= 0 && maxDistSq > tolSq)
                {
                    keep[split] = true;
                    stack.Push((start, split));
                    stack.Push((split, end));
                }
            }

            var output = new List<Point>(n);
            for (int i = 0; i < n; i++)
            {
                if (keep[i])
                    output.Add(points[i]);
            }
            return output;
        }

        private static void PropagateMetadata(Stroke source, Stroke fragment)
        {
            if (source == null || fragment == null) return;
            if (source.ContainsPropertyData(UInkConversion.LogicalPenKindGuid)
                && !fragment.ContainsPropertyData(UInkConversion.LogicalPenKindGuid))
            {
                fragment.AddPropertyData(
                    UInkConversion.LogicalPenKindGuid,
                    source.GetPropertyData(UInkConversion.LogicalPenKindGuid));
            }
            if (source.ContainsPropertyData(UInkConversion.ImportedOpacityGuid)
                && !fragment.ContainsPropertyData(UInkConversion.ImportedOpacityGuid))
            {
                fragment.AddPropertyData(
                    UInkConversion.ImportedOpacityGuid,
                    source.GetPropertyData(UInkConversion.ImportedOpacityGuid));
            }
        }

        private sealed class SizeRun
        {
            public readonly List<Point> Points = new();
            public double Width;
            public double Height;
            public Rect Bounds = Rect.Empty;
        }

        private static List<SizeRun> SplitIntoSizeRuns(IReadOnlyList<EraserSample> samples, bool isCircle)
        {
            var runs = new List<SizeRun>();
            SizeRun current = null;
            Point lastValidPoint = default;
            bool hasLastPoint = false;

            for (int i = 0; i < samples.Count; i++)
            {
                EraserSample s = samples[i];
                if (!double.IsFinite(s.Point.X) || !double.IsFinite(s.Point.Y)
                    || !double.IsFinite(s.Width) || !double.IsFinite(s.Height)
                    || s.Width <= 0 || s.Height <= 0)
                    continue;

                double w = ClampDimension(s.Width);
                double h = ClampDimension(s.Height);

                if (current == null
                    || Math.Abs(w - current.Width) > SizeRunToleranceDip
                    || Math.Abs(h - current.Height) > SizeRunToleranceDip)
                {
                    current = new SizeRun { Width = w, Height = h };
                    if (hasLastPoint)
                        AddPointToRun(current, lastValidPoint);
                    runs.Add(current);
                }

                AddPointToRun(current, s.Point);
                lastValidPoint = s.Point;
                hasLastPoint = true;
            }

            return runs;
        }

        private static void AddPointToRun(SizeRun run, Point pt)
        {
            if (run.Points.Count > 0)
            {
                Point prev = run.Points[^1];
                if (Math.Abs(prev.X - pt.X) < 1e-4 && Math.Abs(prev.Y - pt.Y) < 1e-4)
                    return;
            }
            run.Points.Add(pt);
            double halfW = run.Width * 0.5 + 2.0;
            double halfH = run.Height * 0.5 + 2.0;
            run.Bounds.Union(new Rect(pt.X - halfW, pt.Y - halfH, halfW * 2.0, halfH * 2.0));
        }

        private static double ClampDimension(double value) =>
            Math.Clamp(double.IsFinite(value) ? value : MinShapeDip, MinShapeDip, MaxShapeDip);

        private static bool IsValidStylusPoint(Point p) =>
            p.X >= StylusPoint.MinXY && p.X <= StylusPoint.MaxXY
            && p.Y >= StylusPoint.MinXY && p.Y <= StylusPoint.MaxXY;
    }
}
