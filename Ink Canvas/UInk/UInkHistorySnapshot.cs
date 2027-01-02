using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.UInk
{
    // 仅在 UI 线程使用。按引用匹配历史，避免回放时改写原 Stroke 或重挂元素。
    internal sealed class UInkHistorySnapshot : UInkHistoryReplay
    {
        private readonly Dictionary<object, int> owners = new(ReferenceEqualityComparer.Instance);
        private readonly List<(object Item, int Group)> order = new();
        private readonly Dictionary<Stroke, StylusPointCollection> points = new();
        private readonly Dictionary<Stroke, (DrawingAttributes Value, bool NeedsClone)> attributes = new();
        private readonly Dictionary<FilledGlyphStroke, Geometry> geometries = new();
        internal readonly Dictionary<UIElement, Transform> ElementTransforms = new();

        private int group;

        internal UInkHistorySnapshot(TimeMachineHistory[] history)
        {
            if (history == null) return;
            for (group = 0; group < history.Length; group++) Apply(history[group]);
        }

        protected override void Strokes(StrokeCollection strokes, bool insert)
        {
            if (strokes != null)
                foreach (var stroke in strokes) ChangeMembership(stroke, insert);
        }

        protected override void Element(UIElement element, bool insert) => ChangeMembership(element, insert);
        private void ChangeMembership(object item, bool insert)
        {
            if (!insert) owners.Remove(item);
            else if (owners.TryAdd(item, group)) order.Add((item, group));
        }

        protected override bool Contains(object item) => owners.ContainsKey(item);
        protected override void SetPoints(Stroke stroke, StylusPointCollection value) => points[stroke] = value;
        protected override void SetAttributes(Stroke stroke, DrawingAttributes value, bool clone) => attributes[stroke] = (value, clone);
        protected override void SetTransform(UIElement element, Transform value) => ElementTransforms[element] = value;

        protected override void TransformPoints(Stroke stroke, Matrix matrix)
        {
            var current = points.TryGetValue(stroke, out var value) ? value : stroke.StylusPoints;
            points[stroke] = CreateTransformedPoints(current, matrix);
        }

        protected override void SetGeometry(FilledGlyphStroke glyph, Geometry geometry)
        {
            if (glyph != null && geometry != null)
                geometries[glyph] = geometry;
        }

        protected override void TransformGeometry(FilledGlyphStroke glyph, Matrix matrix)
        {
            if (glyph == null) return;
            var current = geometries.TryGetValue(glyph, out var value) ? value : glyph.GlyphGeometry;
            if (current != null)
                geometries[glyph] = FilledGlyphStroke.TransformGeometry(current, matrix);
        }

        // 已撤销的后续链条目没有独立基线，链首逆变换已经还原到撤销前状态。
        protected override bool TransformUndoneAffineContinuation => false;

        internal void InstallStrokes(StrokeCollection destination)
        {
            // 曾在场时生效的编辑也属于历史对象，后续撤销删除时仍需保留。
            foreach (var pair in points) pair.Key.StylusPoints = pair.Value;
            foreach (var pair in geometries) pair.Key.SetGeometry(pair.Value);
            foreach (var pair in attributes)
                pair.Key.DrawingAttributes = pair.Value.Value.Clone();
            var final = new UInkStrokeCollection();
            foreach (var stroke in Visible<Stroke>()) final.AppendNew(stroke);
            if (final.Count != 0) destination.Add(final);
        }

        internal int Owner(object item) => owners.GetValueOrDefault(item, -1);

        internal bool TryGetPoints(Stroke stroke, out StylusPointCollection value) => points.TryGetValue(stroke, out value);
        internal bool TryGetAttributes(Stroke stroke, out (DrawingAttributes Value, bool NeedsClone) value) => attributes.TryGetValue(stroke, out value);
        internal bool TryGetGeometry(FilledGlyphStroke glyph, out Geometry value) => geometries.TryGetValue(glyph, out value);

        internal IEnumerable<T> Visible<T>() where T : class
        {
            // 删除后重新插入的对象只在最后一次加入的位置输出。
            foreach (var (item, group) in order)
                if (item is T value && Owner(item) == group) yield return value;
        }

        internal StrokeCollection CloneLegacyStrokes()
        {
            // 旧格式保留 Stroke 子类及所有扩展属性，编辑只写入副本。
            var copies = new UInkStrokeCollection();
            foreach (var stroke in Visible<Stroke>())
            {
                var copy = stroke.Clone();
                if (points.TryGetValue(stroke, out var p)) copy.StylusPoints = p.Clone();
                if (stroke is FilledGlyphStroke glyph && copy is FilledGlyphStroke glyphCopy
                    && geometries.TryGetValue(glyph, out var geom))
                    glyphCopy.SetGeometry(geom);
                if (attributes.TryGetValue(stroke, out var da)) copy.DrawingAttributes = da.Value.Clone();
                copies.AppendNew(copy);
            }
            return copies;
        }

        internal void CaptureStrokes(UInkPageInput page, StrokeCollection live)
        {
            var copies = new UInkStrokeCollection();
            IEnumerable<Stroke> source = live ?? Visible<Stroke>();
            foreach (var stroke in source)
            {
                if (stroke.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid)) continue;
                // 只交付普通 Stroke。识别字形等子类可能持有 UI Geometry，点与 DA 必须独占。
                var p = live == null ? points.GetValueOrDefault(stroke) ?? stroke.StylusPoints : stroke.StylusPoints;
                var da = live == null ? attributes.GetValueOrDefault(stroke).Value ?? stroke.DrawingAttributes : stroke.DrawingAttributes;
                var copy = new Stroke(p.Clone(), da.Clone());
                if (stroke.ContainsPropertyData(UInkConversion.LogicalPenKindGuid) &&
                    stroke.GetPropertyData(UInkConversion.LogicalPenKindGuid) is int kind)
                    copy.AddPropertyData(UInkConversion.LogicalPenKindGuid, kind);
                if (stroke.ContainsPropertyData(UInkConversion.ImportedOpacityGuid) &&
                    stroke.GetPropertyData(UInkConversion.ImportedOpacityGuid) is float opacity)
                    copy.AddPropertyData(UInkConversion.ImportedOpacityGuid, opacity);
                if (stroke is FilledGlyphStroke glyph)
                {
                    // 保存工作线程只访问冻结的独立几何。验证失败时从真实字形提取轮廓，不能把命中框当轮廓。
                    var geom = live == null ? geometries.GetValueOrDefault(glyph) ?? glyph.GlyphGeometry : glyph.GlyphGeometry;
                    var outline = geom.CloneCurrentValue();
                    outline.Freeze();
                    (page.GlyphFallbacks ??= new Dictionary<Stroke, Geometry>()).Add(copy, outline);
                }
                IccShapeDescriptor.CopyProperties(stroke, copy);
                GeometryConstructionStroke.CopyProperty(stroke, copy);
                copies.AppendNew(copy);
                page.StrokeOwners.Add(Owner(stroke));
            }
            page.Strokes = copies;
        }
    }
}
