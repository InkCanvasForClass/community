using System;
using System.Collections.Generic;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.UInk
{
    /// <summary>ICC WPF 墨迹与 UInk 公共几何、样式的转换。</summary>
    public static class UInkConversion
    {
        // P3 在收笔时写入 int 型 UInkInkType；Native 荧光笔可能没有设置 DA.IsHighlighter。
        public static readonly Guid LogicalPenKindGuid = new("fe1d49b1-071b-47bc-8ff8-280e1af1d25f");
        public static readonly Guid ImportedOpacityGuid = new("5ecccf6a-c176-4567-9ab9-7bceeed2c8c3");
        internal static void SetLogicalPenKind(Stroke stroke, bool highlighter) =>
            stroke.AddPropertyData(LogicalPenKindGuid, (int)(highlighter ? UInkInkType.Highlighter : UInkInkType.Pen));

        internal static void SetLogicalEraser(Stroke stroke) =>
            stroke.AddPropertyData(LogicalPenKindGuid, (int)UInkInkType.Erase);

        public static bool IsLogicalEraser(Stroke stroke) =>
            stroke != null &&
            stroke.ContainsPropertyData(LogicalPenKindGuid) &&
            stroke.GetPropertyData(LogicalPenKindGuid) is int kind &&
            kind == (int)UInkInkType.Erase;

        public static bool IsLogicalHighlighter(Stroke stroke) => !IsLogicalEraser(stroke) && (
            stroke.DrawingAttributes.IsHighlighter ||
            (stroke.ContainsPropertyData(LogicalPenKindGuid) && stroke.GetPropertyData(LogicalPenKindGuid) is int kind &&
             kind == (int)UInkInkType.Highlighter));

        public static UInkInk StrokeToInk(Stroke stroke, uint contentId = 0, uint undoId = 0,
            UInkCoordinateMap map = null, Action<string> note = null)
        {
            if (stroke.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid)) return null;
            map ??= UInkCoordinateMap.Identity;
            var da = stroke.DrawingAttributes;
            bool rectangle = da.StylusTip == StylusTip.Rectangle;
            var transform = da.StylusTipTransform;
            double w = da.Width, h = da.Height;
            double wx = w * transform.M11, hx = h * transform.M21;
            double wy = w * transform.M12, hy = h * transform.M22;
            double diameter;
            if (rectangle)
            {
                // NIB-2/3：斜交矩形用轴对齐外接框近似，纯轴缩放或交换两轴保持精确。
                bool aligned = (transform.M12 == 0 && transform.M21 == 0) ||
                    (transform.M11 == 0 && transform.M22 == 0);
                if (!aligned) note?.Invoke("tipTransformApprox");
                w = Math.Abs(wx) + Math.Abs(hx);
                h = Math.Abs(wy) + Math.Abs(hy);
                diameter = h;
            }
            else
            {
                // INK-5：圆形回退保持椭圆面积，纯旋转不会改变等效直径。
                if (wx * wx + hx * hx != wy * wy + hy * hy || wx * wy + hx * hy != 0)
                    note?.Invoke("ellipseWidthApprox");
                diameter = Math.Sqrt(w * h * Math.Abs(transform.Determinant));
            }
            bool isErase = IsLogicalEraser(stroke);
            // INK-9/10：优先保留导入的公共值。原生 WPF 荧光使用固定 0.5 的容器透明度。
            float opacity = isErase ? 1f :
                stroke.ContainsPropertyData(ImportedOpacityGuid) &&
                stroke.GetPropertyData(ImportedOpacityGuid) is float imported
                    ? imported : da.IsHighlighter ? 0.5f : da.Color.A / 255f;
            var points = da.FitToCurve ? stroke.GetBezierStylusPoints() : stroke.StylusPoints;
            // WPF interpolates fitted pressure through float arc lengths. Very short segments
            // after long paths can collapse the denominator to zero and produce NaN pressure.
            // Recompute pressure samples with double precision while retaining WPF's curve.
            var fittedPressures = da.FitToCurve
                ? GetFittedPressureFactors(stroke.StylusPoints, points) : null;
            var ink = new UInkInk
            {
                ContentId = contentId, UndoId = undoId,
                InkType = isErase
                    ? (int)UInkInkType.Erase
                    : (IsLogicalHighlighter(stroke) ? (int)UInkInkType.Highlighter : (int)UInkInkType.Pen),
                Color = new UInkColor { Fallback = isErase ? 0u : RgbOf(da.Color) }, Opacity = opacity,
                Nib = rectangle ? new UInkNib { Shape = 1, Aspect = (float)(w / h), Orientation = 0 } : null,
                Points = new UInkPoint[points.Count]
            };
            if (rectangle && (!float.IsFinite(ink.Nib.Aspect.Value) || ink.Nib.Aspect.Value <= 0))
                throw new InvalidOperationException("Nib aspect exceeds the UInk float32 range.");
            bool ignorePressure = da.IgnorePressure;
            var previous = new Point();
            for (int i = 0; i < points.Count; i++)
            {
                var p = points[i];
                var absolute = map.FromDip(p.X, p.Y);
                float pressure = fittedPressures == null ? p.PressureFactor : fittedPressures[i];
                if (fittedPressures != null && !float.IsFinite(p.PressureFactor))
                    note?.Invoke("fitPressureInterpolationRecovered");
                if (!float.IsFinite(pressure))
                {
                    note?.Invoke("pressureFallback");
                    pressure = i > 0 && fittedPressures != null ? fittedPressures[i - 1] : 0.5f;
                }
                if (pressure < 0 || pressure > 1) note?.Invoke("pressureClamped");
                pressure = Math.Clamp(pressure, 0f, 1f);
                float q = ignorePressure ? 1f : 0.25f + 1.5f * pressure;
                var point = new UInkPoint((float)(absolute.X - previous.X), (float)(absolute.Y - previous.Y),
                    (float)map.LengthFromDip(q * diameter));
                if (!float.IsFinite(point.X) || !float.IsFinite(point.Y) || !float.IsFinite(point.Width) || point.Width <= 0)
                    throw new InvalidOperationException("Ink geometry exceeds the UInk float32 range.");
                ink.Points[i] = point;
                previous = absolute;
            }
            if (stroke.ContainsPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid))
                ink.Extra = new Dictionary<string, string> { ["icc:recognized/v1"] = "1" };
            if (GeometryConstructionStroke.TryGetExtraPayload(stroke, out string geometryPayload))
            {
                ink.Extra ??= new Dictionary<string, string>();
                ink.Extra[GeometryConstructionStroke.ExtraKey] = geometryPayload;
            }
            if (ink.Points.Length == 1 && stroke.ContainsPropertyData(IccShapeDescriptor.FocusProperty))
                WriteFocusStyle(stroke, ink, map);
            return ink;
        }

        private static float[] GetFittedPressureFactors(StylusPointCollection source, StylusPointCollection fitted)
        {
            var result = new float[fitted.Count];
            if (fitted.Count == 0 || source.Count == 0) return result;
            if (source.Count == 1)
            {
                Array.Fill(result, source[0].PressureFactor);
                return result;
            }

            // Mirror WPF's distance-based interpolation without its float precision loss.
            var cumulative = new double[source.Count];
            for (int i = 1; i < source.Count; i++)
                cumulative[i] = cumulative[i - 1] + Distance(source[i - 1], source[i]);

            double fittedLength = 0;
            int segment = 0;
            for (int i = 0; i < fitted.Count; i++)
            {
                if (i == 0)
                {
                    result[i] = source[0].PressureFactor;
                    continue;
                }
                if (i == fitted.Count - 1)
                {
                    result[i] = source[^1].PressureFactor;
                    continue;
                }

                fittedLength += Distance(fitted[i - 1], fitted[i]);
                while (segment < source.Count - 2 && fittedLength >= cumulative[segment + 1])
                    segment++;

                if (fittedLength >= cumulative[^1])
                {
                    result[i] = source[^1].PressureFactor;
                    continue;
                }

                // Duplicate source samples have no interpolation interval.
                while (segment < source.Count - 2 && cumulative[segment + 1] <= cumulative[segment])
                    segment++;

                double span = cumulative[segment + 1] - cumulative[segment];
                if (!(span > 0))
                {
                    result[i] = source[segment].PressureFactor;
                    continue;
                }

                double t = Math.Clamp((fittedLength - cumulative[segment]) / span, 0, 1);
                double p0 = source[segment].PressureFactor;
                double p1 = source[segment + 1].PressureFactor;
                result[i] = (float)(p0 + (p1 - p0) * t);
            }

            return result;
        }

        private static double Distance(StylusPoint a, StylusPoint b)
        {
            double dx = Math.Abs(b.X - a.X);
            double dy = Math.Abs(b.Y - a.Y);
            double max = Math.Max(dx, dy);
            if (max == 0) return 0;
            double min = Math.Min(dx, dy);
            return max * Math.Sqrt(1 + (min / max) * (min / max));
        }

        public static List<UInkInk> StrokesToInks(StrokeCollection strokes, uint startContentId = 0, uint undoId = 0)
        {
            var inks = new List<UInkInk>(strokes.Count);
            foreach (var stroke in strokes)
            {
                var ink = StrokeToInk(stroke, startContentId, undoId);
                if (ink == null) continue;
                inks.Add(ink);
                startContentId++;
                undoId++;
            }
            return inks;
        }

        public static StrokeCollection InksToStrokes(IEnumerable<UInkInk> inks)
        {
            var strokes = new UInkStrokeCollection();
            foreach (var ink in inks)
            {
                var stroke = InkToStroke(ink);
                if (stroke != null) strokes.AppendNew(stroke);
            }
            return strokes;
        }

        /// <summary>
        /// Applies a UInk 1.1 <see cref="UInkInkType.Erase"/> block (Inkeys add-on, INK-11)
        /// onto preceding strokes in <paramref name="targetStrokes"/> via vector truncation.
        /// </summary>
        internal static StrokeEraseResult ApplyEraseInk(
            UInkInk ink,
            StrokeCollection targetStrokes,
            UInkCoordinateMap map = null,
            Action<string> note = null,
            Guid? frozenPropertyGuid = null)
        {
            var empty = new StrokeEraseResult();
            if (ink == null || ink.InkType != (int)UInkInkType.Erase
                || ink.Points == null || ink.Points.Length == 0
                || targetStrokes == null || targetStrokes.Count == 0)
                return empty;

            map ??= UInkCoordinateMap.Identity;
            bool rectangle = ink.Nib?.Shape == 1;
            double aspect = 1.0;
            if (rectangle)
            {
                if (!ink.Nib.Aspect.HasValue || !float.IsFinite(ink.Nib.Aspect.Value) || ink.Nib.Aspect.Value <= 0f)
                {
                    note?.Invoke("NIB-6");
                    rectangle = false;
                }
                else
                {
                    aspect = ink.Nib.Aspect.Value;
                    if (ink.Nib.Orientation == 1)
                        note?.Invoke("nibDirectionApprox");
                }
            }

            var samples = new List<EraserSample>(ink.Points.Length);
            double x = 0, y = 0;
            for (int i = 0; i < ink.Points.Length; i++)
            {
                var p = ink.Points[i];
                // INK-4: accumulate relative deltas in double precision.
                x += p.X;
                y += p.Y;
                Point dip = map.ToDip(x, y);
                double heightDip = map.LengthToDip(p.Width);
                if (!CanCreateStylusPoint(dip) || !double.IsFinite(heightDip) || heightDip <= 0)
                    continue;
                double widthDip = rectangle ? heightDip * aspect : heightDip;
                if (!double.IsFinite(widthDip) || widthDip <= 0)
                    continue;
                samples.Add(new EraserSample(dip, widthDip, heightDip));
            }
            if (samples.Count == 0)
                return empty;

            return StrokeEraseHelper.ApplyAreaErase(
                targetStrokes,
                samples,
                isCircle: !rectangle,
                frozenPropertyGuid: frozenPropertyGuid);
        }

        public static Stroke InkToStroke(UInkInk ink, UInkCoordinateMap map = null, Action<string> note = null)
        {
            if (ink.InkType == (int)UInkInkType.Erase) { note?.Invoke("INK-11"); return null; }
            if (ink.Points == null || ink.Points.Length == 0) return null;
            map ??= UInkCoordinateMap.Identity;
            float min = float.MaxValue, max = 0;
            foreach (var p in ink.Points)
            {
                min = Math.Min(min, p.Width);
                max = Math.Max(max, p.Width);
            }
            bool constant = min == max;
            bool rectangle = ink.Nib?.Shape == 1;
            if (rectangle && ink.Nib.Orientation == 1) note?.Invoke("nibDirectionApprox");
            if (!rectangle && ink.Cap.GetValueOrDefault() != 0) note?.Invoke("capApprox");
            bool advanced = ink.InkType == (int)UInkInkType.AdvancedHighlighter;
            if (advanced) note?.Invoke("INK-12");
            if (ink.Color?.Components != null) note?.Invoke("COLOR-2");

            double aspect = rectangle ? ink.Nib.Aspect ?? 1 : 1;
            double maxDip = map.LengthToDip(max);
            if (!double.IsFinite(maxDip) || !double.IsFinite(aspect) || maxDip <= 0 || aspect <= 0 || min <= 0)
                return null;
            // INK-5 / D4：共同基准须同时满足压力范围、DA 高度与 B·aspect 的宽度限制。
            // float32 写回可使合法的 7:1 略微超界，比较时留相对舍入容差。
            double pressureMin = constant ? maxDip : maxDip / 1.75;
            double pressureMax = constant ? maxDip : map.LengthToDip(min) * 4 * (1 + 1e-6);
            if (pressureMin > pressureMax) note?.Invoke("widthRangeApprox");
            double tipMin = Math.Max(DrawingAttributes.MinHeight, DrawingAttributes.MinWidth / aspect);
            double tipMax = Math.Min(DrawingAttributes.MaxHeight, DrawingAttributes.MaxWidth / aspect);
            double basis = pressureMin;
            if (tipMin <= tipMax) basis = Math.Clamp(basis, tipMin, tipMax);
            if (tipMin > tipMax || tipMax < pressureMin || tipMin > Math.Max(pressureMax, pressureMin))
                note?.Invoke("tipSizeApprox");
            var da = new DrawingAttributes
            {
                IgnorePressure = constant, FitToCurve = false,
                IsHighlighter = advanced || ink.InkType == (int)UInkInkType.Highlighter,
                StylusTip = rectangle ? StylusTip.Rectangle : StylusTip.Ellipse,
                Width = Math.Clamp(basis * aspect, DrawingAttributes.MinWidth, DrawingAttributes.MaxWidth),
                Height = Math.Clamp(basis, DrawingAttributes.MinHeight, DrawingAttributes.MaxHeight),
                Color = BlockColor(ink.Color, ink.Opacity)
            };

            basis = da.Height;
            double x = 0, y = 0;
            var points = new StylusPointCollection(ink.Points.Length);
            foreach (var p in ink.Points)
            {
                // INK-4：位移先按 double 累加，再以绝对坐标映射视口。
                x += p.X;
                y += p.Y;
                var dip = map.ToDip(x, y);
                if (!CanCreateStylusPoint(dip))
                {
                    note?.Invoke("coordinateRange");
                    return null;
                }
                float pressure = constant ? 0.5f : (float)Math.Clamp((map.LengthToDip(p.Width) / basis - 0.25) / 1.5, 0, 1);
                points.Add(new StylusPoint(dip.X, dip.Y, pressure));
            }
            var stroke = new Stroke(points, da);
            stroke.AddPropertyData(ImportedOpacityGuid, ink.Opacity);
            if (ink.Extra != null &&
                ink.Extra.TryGetValue(GeometryConstructionStroke.ExtraKey, out string geometryPayload))
                GeometryConstructionStroke.RestoreProperty(stroke, geometryPayload);
            if (ink.Extra != null && ink.Extra.TryGetValue("icc:recognized/v1", out string flag) && flag == "1")
                stroke.AddPropertyData(ModernInkAnalyzer.ShapeStrokePropertyGuid, true);
            if (ink.Points.Length == 1 && ink.Extra != null && ink.Extra.TryGetValue("icc:focus/v1", out string focus))
                RestoreFocusStyle(stroke, ink, map, focus);
            return stroke;
        }

        // ICC 焦点保持 Ink。公共可见宽度相同的单点可以有不同的 DA 基准宽与压力。
        private static void WriteFocusStyle(Stroke stroke, UInkInk ink, UInkCoordinateMap map)
        {
            var da = stroke.DrawingAttributes;
            if (da.Width != da.Height || ink.Nib != null || !da.StylusTipTransform.IsIdentity) return;
            float pressure = stroke.StylusPoints[0].PressureFactor;
            int flags = (da.IgnorePressure ? 1 : 0) | (da.FitToCurve ? 2 : 0);
            (ink.Extra ??= new Dictionary<string, string>())["icc:focus/v1"] =
                FormattableString.Invariant($"{flags},{pressure:R},{map.LengthFromDip(da.Width):R}");
        }

        private static void RestoreFocusStyle(Stroke stroke, UInkInk ink, UInkCoordinateMap map, string payload)
        {
            var parts = payload.Split(',');
            var culture = System.Globalization.CultureInfo.InvariantCulture;
            var number = System.Globalization.NumberStyles.Float;
            if (ink.Nib != null || parts.Length != 3 || !int.TryParse(parts[0], out int flags) || flags < 0 || flags > 3 ||
                !float.TryParse(parts[1], number, culture, out float pressure) || !(pressure >= 0 && pressure <= 1) ||
                !double.TryParse(parts[2], number, culture, out double basis)) return;
            float factor = (flags & 1) != 0 ? 1f : 0.25f + 1.5f * pressure;
            double width = map.LengthToDip(basis);
            if (!(width >= DrawingAttributes.MinWidth && width <= DrawingAttributes.MaxWidth) ||
                Math.Abs(basis * factor - ink.Points[0].Width) > 1e-6 * ink.Points[0].Width) return;
            var da = stroke.DrawingAttributes;
            da.Width = da.Height = width;
            da.IgnorePressure = (flags & 1) != 0;
            da.FitToCurve = (flags & 2) != 0;
            var point = stroke.StylusPoints[0];
            point.PressureFactor = pressure;
            stroke.StylusPoints[0] = point;
            stroke.AddPropertyData(IccShapeDescriptor.FocusProperty, true);
        }

        // INK-4/6：WPF 会静默钳制越界坐标，导入时按原块跳过并报告损失。
        private static bool CanCreateStylusPoint(Point p) =>
            p.X >= StylusPoint.MinXY && p.X <= StylusPoint.MaxXY &&
            p.Y >= StylusPoint.MinXY && p.Y <= StylusPoint.MaxXY;

        private static Color BlockColor(UInkColor color, float opacity)
        {
            uint rgb = color?.Fallback ?? 0;
            return Color.FromArgb((byte)Math.Round(Math.Clamp(opacity, 0, 1) * 255f),
                (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        }

        // ---------- UInkShape → Stroke（读侧渲染） ----------

        /// <summary>
        /// 返回 Shape 的首条原生笔画，整组转换由带 parts 参数的 BlockToStroke 提供。
        /// </summary>
        public static Stroke ShapeToStroke(UInkShape shape, UInkCoordinateMap map = null, Action<string> note = null) =>
            shape == null ? null : BlockToStroke(shape,map ?? UInkCoordinateMap.Identity,note,out _);

        internal static Stroke ShapeOutline(UInkShape shape, UInkCoordinateMap map = null, Action<string> note = null)
        {
            if (shape?.Geometry == null) return null;
            var points = ComputeShapeOutlinePoints(shape.ShapeType, shape.Geometry);
            if (points.Count < 2) return null;

            var color = shape.Stroke?.Color ?? shape.Fill?.Color ?? new UInkColor();
            float opacity = shape.Stroke?.Opacity ?? shape.Fill?.Opacity ?? 1f;
            float width = shape.Stroke != null && shape.Stroke.Width > 0
                ? shape.Stroke.Width
                : (shape.Fill != null ? 8f : 4f); // 仅填充时用较粗描边近似

            map ??= UInkCoordinateMap.Identity;
            double mappedWidth = map.LengthToDip(width);
            if (!double.IsFinite(mappedWidth)) return null;
            double tip = Math.Clamp(mappedWidth, DrawingAttributes.MinWidth, DrawingAttributes.MaxWidth);
            if (mappedWidth != tip) note?.Invoke("tipSizeApprox");
            if (color.Components != null) note?.Invoke("COLOR-2");
            if (shape.Stroke?.UnknownMarker == true) note?.Invoke("shapeMarkerApprox");
            if (shape.Fill != null && !IccShapeDescriptor.IsPublicGlyph(shape)) note?.Invoke("shapeFillOutline");
            if (shape.Geometry is UInkRectGeometry rect && rect.CornerRadiusX > 0) note?.Invoke("shapeCornerApprox");
            if (shape.Stroke?.LineCap > 0) note?.Invoke("shapeCapApprox");
            if (shape.Stroke?.LineJoin > 0) note?.Invoke("shapeJoinApprox");
            var da = new DrawingAttributes
            {
                Color = BlockColor(color, opacity),
                Width = tip, Height = tip, IgnorePressure = true,
                FitToCurve = false,
            };
            var sps = new StylusPointCollection(points.Count);
            foreach (var (x, y) in points)
            {
                var p = map.ToDip(x, y);
                if (!CanCreateStylusPoint(p))
                {
                    note?.Invoke("coordinateRange");
                    return null;
                }
                sps.Add(new StylusPoint(p.X, p.Y, 0.5f));
            }
            return new Stroke(sps, da);
        }

        /// <summary>内容块 → Stroke 分发（Ink→InkToStroke，Shape→ShapeToStroke，Media→null）。供撤回适配/映射器使用。</summary>
        public static Stroke BlockToStroke(IUInkContentBlock block, UInkCoordinateMap map = null, Action<string> note = null) => block switch
        {
            UInkInk ink => InkToStroke(ink, map, note),
            UInkShape shape => ShapeToStroke(shape, map, note),
            _ => null,
        };

        internal static Stroke BlockToStroke(IUInkContentBlock block, UInkCoordinateMap map, Action<string> note,
            out StrokeCollection parts)
        {
            parts = null;
            if (block is not UInkShape shape) return BlockToStroke(block, map, note);
            map ??= UInkCoordinateMap.Identity;
            try { parts = IccShapeDescriptor.Restore(shape, map); }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is System.IO.InvalidDataException || ex is ArithmeticException)
            {
                note?.Invoke("shapeDescriptorInvalid");
            }
            if (parts == null)
            {
                var outline = ShapeOutline(shape, map, note);
                if (outline == null) return null;
                try { parts = IccShapeDescriptor.ImportPublic(shape, outline, map, note); }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                    ex is System.IO.InvalidDataException || ex is ArithmeticException)
                {
                    note?.Invoke("shapeOutline");
                    return outline;
                }
            }
            return parts.Count == 0 ? null : parts[0];
        }

        internal static List<(double x, double y)> ComputeShapeOutlinePoints(int shapeType, UInkShapeGeometry geometry)
        {
            var list = new List<(double, double)>();
            switch (shapeType)
            {
                case (int)UInkShapeType.Line:
                case (int)UInkShapeType.Polyline:
                case (int)UInkShapeType.Polygon:
                {
                    if (geometry is UInkLineGeometry line && line.Points.Count >= 2)
                    {
                        foreach (var p in line.Points)
                            list.Add((p.X, p.Y));
                        if (shapeType == (int)UInkShapeType.Polygon && line.Points.Count >= 3)
                            list.Add((line.Points[0].X, line.Points[0].Y)); // 闭合
                    }
                    break;
                }
                case (int)UInkShapeType.Rectangle:
                case (int)UInkShapeType.Ellipse:
                {
                    if (geometry is UInkRectGeometry r)
                    {
                        var rx = r.Width / 2f;
                        var ry = r.Height / 2f;
                        if (shapeType == (int)UInkShapeType.Rectangle)
                        {
                            AddCorner(list, r.CenterX, r.CenterY, rx, ry, r.Rotation ?? 0f, -1, -1);
                            AddCorner(list, r.CenterX, r.CenterY, rx, ry, r.Rotation ?? 0f, +1, -1);
                            AddCorner(list, r.CenterX, r.CenterY, rx, ry, r.Rotation ?? 0f, +1, +1);
                            AddCorner(list, r.CenterX, r.CenterY, rx, ry, r.Rotation ?? 0f, -1, +1);
                            AddCorner(list, r.CenterX, r.CenterY, rx, ry, r.Rotation ?? 0f, -1, -1); // 闭合
                        }
                        else
                        {
                            AddEllipsePoints(list, r.CenterX, r.CenterY, rx, ry, r.Rotation ?? 0f);
                        }
                    }
                    break;
                }
                case (int)UInkShapeType.Square:
                {
                    if (geometry is UInkSquareGeometry s)
                    {
                        var half = s.Size / 2f;
                        AddCorner(list, s.CenterX, s.CenterY, half, half, s.Rotation ?? 0f, -1, -1);
                        AddCorner(list, s.CenterX, s.CenterY, half, half, s.Rotation ?? 0f, +1, -1);
                        AddCorner(list, s.CenterX, s.CenterY, half, half, s.Rotation ?? 0f, +1, +1);
                        AddCorner(list, s.CenterX, s.CenterY, half, half, s.Rotation ?? 0f, -1, +1);
                        AddCorner(list, s.CenterX, s.CenterY, half, half, s.Rotation ?? 0f, -1, -1);
                    }
                    break;
                }
                case (int)UInkShapeType.Circle:
                {
                    if (geometry is UInkCircleGeometry c)
                        AddEllipsePoints(list, c.CenterX, c.CenterY, c.Radius, c.Radius, 0f);
                    break;
                }
            }
            return list;
        }

        private static void AddCorner(List<(double, double)> list, float cx, float cy,
            float rx, float ry, float rot, int sx, int sy)
        {
            double dx = rx * sx, dy = ry * sy;
            double cos = Math.Cos(rot), sin = Math.Sin(rot);
            list.Add((cx + dx * cos - dy * sin, cy + dx * sin + dy * cos));
        }

        private static void AddEllipsePoints(List<(double, double)> list, float cx, float cy,
            float rx, float ry, float rot)
        {
            double cos = Math.Cos(rot), sin = Math.Sin(rot);
            foreach (var p in IccShapeDescriptor.EllipsePoints(new Point(-rx, -ry), new Point(rx, ry), true, true))
                list.Add((cx + p.X * cos - p.Y * sin, cy + p.X * sin + p.Y * cos));
        }

        private static uint RgbOf(Color c) => (uint)((c.R << 16) | (c.G << 8) | c.B);
    }
}
