using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.UInk
{
    internal sealed partial class IccShapeDescriptor
    {
        // 预览频繁被替换，只暂存参数。完成整个工具提交时再确定部件顺序并写 ISF 属性。
        private static readonly ConditionalWeakTable<Stroke, IccShapeDescriptor> Drafts = new();
        internal StrokeCollection Preview(DrawingAttributes attributes)
        {
            if (Kind == Tool.Dot)
                Pressure = 0.8f;
            var strokes = Native(attributes);
            if (strokes.Count > 0)
            {
                Members = strokes.Count;
                Drafts.Add(strokes[0], this);
            }

            return strokes;
        }

        internal static void Commit(StrokeCollection strokes, int mode)
        {
            var parts = new List<(int Index, IccShapeDescriptor Descriptor)>();
            for (int i = 0; i < strokes.Count;)
            {
                var s = strokes[i];
                if (!Drafts.TryGetValue(s, out var d))
                {
                    if (s.StylusPoints.Count < 2)
                    {
                        if (mode is 22 or 23 or 25) s.AddPropertyData(FocusProperty, true);
                        i++;
                        continue;
                    }

                    var kind = s.StylusPoints.Count == 2 ? Tool.Line : Tool.Path;
                    if (mode == 3 || mode == 19)
                        kind = Tool.Rectangle;
                    d = Path(s, kind);
                }

                if (d.Members > strokes.Count - i)
                    break;
                if (d.CaptureStyle(s))
                    parts.Add((i, d));
                i += d.Members;
            }

            // SHAPE-11：焦点、圆心仍是 Ink，只有连续 Shape 部件能组成一个对象。
            for (int start = 0; start < parts.Count;)
            {
                int end = start + 1;
                while (end < parts.Count && parts[end - 1].Index + parts[end - 1].Descriptor.Members == parts[end].Index)
                    end++;
                string id = end - start > 1 ? Guid.NewGuid().ToString() : null;
                for (int i = start; i < end; i++)
                {
                    var d = parts[i].Descriptor;
                    d.ObjectId = id;
                    d.Part = i - start;
                    d.Count = end - start;
                    d.Attach(strokes, parts[i].Index);
                }

                start = end;
            }
        }

        internal static void Recognize(Stroke stroke, Tool kind)
        {
            var d = Path(stroke, kind);
            if (!d.CaptureStyle(stroke))
                return;
            for (int i = 1; i < stroke.StylusPoints.Count; i++)
            {
                if (stroke.StylusPoints[i].PressureFactor == d.Pressure)
                    continue;
                if (!d.IgnorePressure)
                    return; // SHAPE-5：保留有可见笔锋的识别结果。
                d.Pressures = new float[stroke.StylusPoints.Count];
                for (int j = 0; j < d.Pressures.Length; j++)
                    d.Pressures[j] = stroke.StylusPoints[j].PressureFactor;
                break;
            }

            d.Attach(new StrokeCollection { stroke }, 0);
        }

        // ISF 以 HIMETRIC 整数存坐标，量化误差最多半个单位（约 0.019 DIP）；真实编辑的位移远大于此。
        private const double MatchTolerance = 0.05;
        // ISF 同样量化笔宽（4 DIP 读回约 3.99999）。
        private const double WidthTolerance = 1e-3;

        internal static bool TryExport(StrokeCollection strokes, int index, UInkCoordinateMap map, out IccShapeDescriptor d, out UInkShape shape, Geometry glyphOutline = null)
        {
            d = null;
            shape = null;
            var head = strokes[index];
            if (head.ContainsPropertyData(Helpers.InkFadeManager.LaserRenderModeGuid)) return false;

            Geometry resolvedGlyph = glyphOutline ?? (head as Helpers.FilledGlyphStroke)?.GlyphGeometry;
            if (!head.ContainsPropertyData(Property) || head.GetPropertyData(Property) is not string payload)
            {
                if (resolvedGlyph == null)
                    return false;
                // 面积擦二维裁剪生成的 FilledGlyphStroke 在交互阶段不预写描述符，
                // 导出 UInk 1.1 时按实时轮廓延迟生成核心级 Polygon（Fill, Stroke=null）。
                try
                {
                    var rebuilt = BuildGlyphDescriptor(resolvedGlyph, head);
                    if (rebuilt == null) return false;
                    d = rebuilt;
                    shape = d.Export(map);
                    return shape != null;
                }
                catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                    ex is System.IO.InvalidDataException || ex is ArithmeticException)
                {
                    return false;
                }
            }
            // ISF 剪贴板可带第三方属性。单个坏配方回退为当前 Ink。
            try { return Validate(Read(payload),strokes,index,map,out d,out shape, resolvedGlyph); }
            catch (Exception ex) when (ex is ArgumentException || ex is InvalidOperationException ||
                ex is System.IO.InvalidDataException || ex is ArithmeticException)
            {
                return false;
            }
        }

        private static bool Validate(IccShapeDescriptor descriptor,StrokeCollection strokes,int index,UInkCoordinateMap map,
            out IccShapeDescriptor d,out UInkShape shape, Geometry glyphOutline)
        {
            d=descriptor;
            shape=null;
            var head=strokes[index];
            if (d == null || !d.SafeNativeSize() || d.Members > strokes.Count - index || d.Width < DrawingAttributes.MinWidth ||
                d.Width > DrawingAttributes.MaxWidth)
                return false;
            // 字形的实际填充由 DrawCore 持有，选区变换后的命中框不能参与几何拟合。
            if (glyphOutline != null || d.Kind == Tool.Glyph)
            {
                if (glyphOutline == null || d.Kind != Tool.Glyph || d.Members != 1)
                    return false;
                // 描述符只标记 ICC 字形；几何按实际轮廓重建并做面积等价检查（Geometry.IsEmpty 不看面积）。
                var rebuilt = BuildGlyphDescriptor(glyphOutline, head);
                if (rebuilt == null) return false;
                rebuilt.ObjectId = d.ObjectId ?? rebuilt.ObjectId;
                rebuilt.Recognized = d.Recognized;
                d = rebuilt;
                shape = d.Export(map);
                return shape != null;
            }
            if (d.Kind == Tool.Dash || d.Kind == Tool.Dot)
            {
                // 从单条虚线的首笔截取出来的残段不应触发整组的重建。
                if (head.StylusPoints.Count != (d.Kind == Tool.Dot ? 1 : 2))
                    return false;
            }

            var original = d.Native(d.Attributes());
            if (original.Count != d.Members)
                return false;
            bool exact = true;
            Point origin = default, target = default;
            double sx = 0, sy = 0, su = 0, sv = 0;
            long count = 0;
            for (int j = 0; j < original.Count; j++)
            {
                Stroke before = original[j], after = strokes[index + j];
                var da = after.DrawingAttributes;
                if (before.StylusPoints.Count != after.StylusPoints.Count || da.Color != before.DrawingAttributes.Color ||
                    Math.Abs(da.Width - d.Width) > WidthTolerance || Math.Abs(da.Height - d.Width) > WidthTolerance || da.IgnorePressure != d.IgnorePressure || da.IsHighlighter ||
                    da.FitToCurve != d.Fit || da.StylusTip != StylusTip.Ellipse || !da.StylusTipTransform.IsIdentity ||
                    UInkConversion.IsLogicalHighlighter(after))
                    return false;
                if (j > 0 && (!after.ContainsPropertyData(Property) || !Equals(after.GetPropertyData(Property), j)))
                    return false;
                for (int k = 0; k < before.StylusPoints.Count; k++)
                {
                    var sp = before.StylusPoints[k];
                    var actual = after.StylusPoints[k];
                    if (Math.Abs(sp.PressureFactor - actual.PressureFactor) > 1e-6)
                    {
                        // ISF 用整数压力包存放 0.8 等值，只额外接受 WPF 自己解包后的压力。
                        var pressure = StylusPointProperties.NormalPressure;
                        sp.SetPropertyValue(pressure, sp.GetPropertyValue(pressure));
                        if (Math.Abs(sp.PressureFactor - actual.PressureFactor) > 1e-6)
                            return false;
                    }
                    Point p = sp.ToPoint(), q = actual.ToPoint();
                    if (j == 0 && k == 0)
                    {
                        origin = p;
                        target = q;
                    }

                    if ((p - q).Length > MatchTolerance)
                        exact = false;
                    sx += p.X - origin.X;
                    sy += p.Y - origin.Y;
                    su += q.X - target.X;
                    sv += q.Y - target.Y;
                    count++;
                }
            }

            if (!exact)
            {
                // 中心化最小二乘，避免把三个 ISF 量化点的误差放大到整条曲线。
                var center = origin + new Vector(sx / count, sy / count);
                var moved = target + new Vector(su / count, sv / count);
                double xx = 0, xy = 0, yy = 0, xu = 0, xv = 0, yu = 0, yv = 0;
                foreach (var pair in Samples())
                {
                    var p = pair.P - center;
                    var q = pair.Q - moved;
                    xx += p.X * p.X;
                    xy += p.X * p.Y;
                    yy += p.Y * p.Y;
                    xu += p.X * q.X;
                    xv += p.X * q.Y;
                    yu += p.Y * q.X;
                    yv += p.Y * q.Y;
                }

                double trace = xx + yy, det = xx * yy - xy * xy;
                var basis = Matrix.Identity;
                if (det > trace * trace * 1e-12)
                    basis = new Matrix((yy*xu-xy*yu)/det, (yy*xv-xy*yv)/det,
                        (xx*yu-xy*xu)/det, (xx*yv-xy*xv)/det, 0, 0);
                else if (trace > 0)
                {
                    // 共线点只能确定沿线的变化，选择保持夹角的旋转缩放候选。
                    double real = (xu + yv) / trace, imag = (xv - yu) / trace;
                    basis = new Matrix(real, imag, -imag, real, 0, 0);
                }
                // 单点保持单位线性部分；所有候选都必须逐点核验。
                var offset = moved - basis.Transform(center);
                basis.Translate(offset.X, offset.Y);
                if (!basis.HasInverse)
                    return false;
                foreach (var pair in Samples())
                    if ((basis.Transform(pair.P) - pair.Q).Length > MatchTolerance)
                        return false;
                d.Apply(basis);
                d.Edited = true;
            }

            shape = d.Export(map);
            return shape != null;
            IEnumerable<(Point P, Point Q)> Samples()
            {
                for (int j = 0; j < original.Count; j++)
                    for (int k = 0; k < original[j].StylusPoints.Count; k++)
                        yield return (original[j].StylusPoints[k].ToPoint(), strokes[index + j].StylusPoints[k].ToPoint());
            }
        }
    }
}
