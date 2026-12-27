using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas.UInk
{
    // SAVE-2：画布和只读快照共享每条记录的执行顺序，只替换读写成员的方式。
    internal abstract class UInkHistoryReplay
    {
        protected abstract void Strokes(StrokeCollection batch, bool insert);
        protected abstract void Element(UIElement element, bool insert);
        protected abstract bool Contains(object item);
        protected abstract void SetPoints(Stroke stroke, StylusPointCollection points);
        protected abstract void SetAttributes(Stroke stroke, DrawingAttributes attributes, bool clone);
        protected abstract void SetTransform(UIElement element, Transform transform);
        protected abstract void TransformPoints(Stroke stroke, Matrix matrix);
        protected abstract void SetGeometry(FilledGlyphStroke glyph, Geometry geometry);
        protected abstract void TransformGeometry(FilledGlyphStroke glyph, Matrix matrix);

        protected static StylusPointCollection CreateTransformedPoints(StylusPointCollection source, Matrix matrix)
        {
            if (source == null) return null;
            var result = new StylusPointCollection(source.Description, source.Count);
            for (int i = 0; i < source.Count; i++)
            {
                var point = source[i];
                double x = point.X, y = point.Y;
                point.X = x * matrix.M11 + y * matrix.M21 + matrix.OffsetX;
                point.Y = x * matrix.M12 + y * matrix.M22 + matrix.OffsetY;
                result.Add(point);
            }
            return result;
        }

        // 实时画布撤销后续链条目时要对当前点集做逆变换；只读快照按链首重建基线。
        protected virtual bool TransformUndoneAffineContinuation => true;

        private void ApplyAffineManipulation(TimeMachineHistory entry, bool cleared)
        {
            if (entry.AffineAfterPoints != null)
            {
                foreach (var pair in entry.AffineAfterPoints)
                {
                    if (!Contains(pair.Key)) continue;
                    SetPoints(pair.Key, cleared
                        ? CreateTransformedPoints(pair.Value, entry.AffineMatrixInverse)
                        : pair.Value.Clone());
                    if (pair.Key is FilledGlyphStroke glyph)
                    {
                        if (cleared
                            && entry.AffineBeforeGeometries != null
                            && entry.AffineBeforeGeometries.TryGetValue(glyph, out var beforeGeom)
                            && beforeGeom != null)
                        {
                            SetGeometry(glyph, beforeGeom);
                        }
                        else if (entry.AffineAfterGeometries != null
                            && entry.AffineAfterGeometries.TryGetValue(glyph, out var afterGeom)
                            && afterGeom != null)
                        {
                            SetGeometry(glyph, cleared
                                ? FilledGlyphStroke.TransformGeometry(afterGeom, entry.AffineMatrixInverse)
                                : afterGeom);
                        }
                        else
                        {
                            TransformGeometry(glyph, cleared ? entry.AffineMatrixInverse : entry.AffineMatrix);
                        }
                    }
                }
                return;
            }

            if (entry.AffineStrokes == null) return;
            if (cleared && !TransformUndoneAffineContinuation) return;
            Matrix delta = cleared ? entry.AffineMatrixInverse : entry.AffineMatrix;
            foreach (var stroke in entry.AffineStrokes)
            {
                if (!Contains(stroke)) continue;
                TransformPoints(stroke, delta);
                if (stroke is FilledGlyphStroke glyph)
                    TransformGeometry(glyph, delta);
            }
        }

        internal void Apply(TimeMachineHistory entry)
        {
            bool cleared = entry.StrokeHasBeenCleared;
            switch (entry.CommitType)
            {
                case TimeMachineHistoryType.UserInput:
                    Strokes(entry.CurrentStroke, !cleared);
                    if (entry is UInkGroupHistory group)
                        foreach (var element in group.Elements)
                            if (element != null) Element(element, !cleared);
                    break;
                case TimeMachineHistoryType.ShapeRecognition when cleared:
                    Strokes(entry.CurrentStroke, false);
                    Strokes(entry.ReplacedStroke, true);
                    break;
                case TimeMachineHistoryType.ShapeRecognition:
                case TimeMachineHistoryType.Clear:
                    // 同一次点擦的中间残段可同时在两组中，先加入再移除。
                    Strokes(cleared ? entry.ReplacedStroke : entry.CurrentStroke, true);
                    Strokes(cleared ? entry.CurrentStroke : entry.ReplacedStroke, false);
                    break;
                case TimeMachineHistoryType.PluginInkConversion:
                    // 转换状态已应用时，源墨迹已从画布消耗；撤销时才恢复。
                    Strokes(entry.CurrentStroke, !cleared);
                    break;
                case TimeMachineHistoryType.ElementInsert:
                    if (entry.InsertedElement != null) Element(entry.InsertedElement, !cleared);
                    break;
                case TimeMachineHistoryType.Manipulation:
                case TimeMachineHistoryType.DrawingAttributes:
                    bool manipulation = entry.CommitType == TimeMachineHistoryType.Manipulation;
                    if (manipulation && entry.HasAffineTransform)
                        ApplyAffineManipulation(entry, cleared);
                    else if (manipulation && entry.StylusPointDictionary != null)
                        foreach (var pair in entry.StylusPointDictionary)
                            if (Contains(pair.Key)) SetPoints(pair.Key, cleared ? pair.Value.Item1 : pair.Value.Item2);
                    if (manipulation && !entry.HasAffineTransform && entry.GlyphGeometries != null)
                        foreach (var pair in entry.GlyphGeometries)
                            if (Contains(pair.Key)) SetGeometry(pair.Key, cleared ? pair.Value.Item1 : pair.Value.Item2);
                    if (entry.DrawingAttributes != null)
                        foreach (var pair in entry.DrawingAttributes)
                            if (Contains(pair.Key)) SetAttributes(pair.Key, cleared ? pair.Value.Item1 : pair.Value.Item2,
                                manipulation);
                    if (manipulation && entry.ElementTransforms != null)
                        foreach (var pair in entry.ElementTransforms)
                            if (Contains(pair.Key)) SetTransform(pair.Key, cleared ? pair.Value.Item1 : pair.Value.Item2);
                    break;
            }
        }
    }

    internal sealed class UInkCanvasReplay : UInkHistoryReplay
    {
        private readonly InkCanvas canvas;
        private readonly bool includeElements;
        private readonly Action<UIElement> restoreElementLayout;
        private HashSet<Stroke> presentStrokes;
        private HashSet<UIElement> presentElements;
        internal UInkCanvasReplay(InkCanvas canvas, bool includeElements = true, Action<UIElement> restoreElementLayout = null)
        {
            this.canvas = canvas;
            this.includeElements = includeElements;
            this.restoreElementLayout = restoreElementLayout;
        }

        protected override void Strokes(StrokeCollection batch, bool insert)
        {
            if (batch == null || batch.Count == 0) return;
            // 复合组可能已有成员或成员已被擦除，只批量提交实际变化。
            var present = PresentStrokes;
            var changed = new UInkStrokeCollection();
            foreach (var stroke in batch)
                if (insert ? present.Add(stroke) : present.Remove(stroke)) changed.AppendNew(stroke);
            if (changed.Count == 0) return;
            if (insert) canvas.Strokes.Add(changed);
            else canvas.Strokes.Remove(changed);
        }

        protected override void Element(UIElement element, bool insert)
        {
            if (!includeElements || !(insert ? PresentElements.Add(element) : PresentElements.Remove(element))) return;
            if (insert)
            {
                canvas.Children.Add(element);
                restoreElementLayout?.Invoke(element);
            }
            else canvas.Children.Remove(element);
        }

        private HashSet<Stroke> PresentStrokes => presentStrokes ??= new HashSet<Stroke>(canvas.Strokes, ReferenceEqualityComparer.Instance);
        private HashSet<UIElement> PresentElements
        {
            get
            {
                if (presentElements != null) return presentElements;
                presentElements = new HashSet<UIElement>(ReferenceEqualityComparer.Instance);
                foreach (UIElement element in canvas.Children) presentElements.Add(element);
                return presentElements;
            }
        }

        protected override bool Contains(object item) => item is Stroke stroke ? PresentStrokes.Contains(stroke) :
            includeElements && PresentElements.Contains((UIElement)item);
        protected override void SetPoints(Stroke stroke, StylusPointCollection points) => stroke.StylusPoints = points;
        protected override void TransformPoints(Stroke stroke, Matrix matrix) =>
            stroke.StylusPoints = CreateTransformedPoints(stroke.StylusPoints, matrix);
        protected override void SetGeometry(FilledGlyphStroke glyph, Geometry geometry) =>
            glyph.SetGeometry(geometry);
        protected override void TransformGeometry(FilledGlyphStroke glyph, Matrix matrix) =>
            glyph.SetGeometry(FilledGlyphStroke.TransformGeometry(glyph.GlyphGeometry, matrix));
        protected override void SetAttributes(Stroke stroke, DrawingAttributes attributes, bool clone) =>
            stroke.DrawingAttributes = attributes?.Clone();
        protected override void SetTransform(UIElement element, Transform transform) =>
            element.SetCurrentValue(UIElement.RenderTransformProperty, transform.CloneCurrentValue());
    }
}
