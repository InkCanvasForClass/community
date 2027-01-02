using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using WpfCanvas = System.Windows.Controls.Canvas;
using Ink_Canvas.UInk;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private GeometryConstructionKind _activeGeometryConstructionKind;
        private int _activeGeometryConstructionVariant;
        private readonly Dictionary<object, Tuple<GeometryConstructionKind, int>> _parametricGeometryButtonMap =
            new Dictionary<object, Tuple<GeometryConstructionKind, int>>();

        private void RegisterParametricGeometryButton(
            object button, GeometryConstructionKind kind, int variant = 0)
        {
            if (button == null) return;
            _parametricGeometryButtonMap[button] = Tuple.Create(kind, variant);
        }

        private bool TryGetParametricGeometryButton(
            object button, out GeometryConstructionKind kind, out int variant)
        {
            if (button != null && _parametricGeometryButtonMap.TryGetValue(button, out var registration))
            {
                kind = registration.Item1;
                variant = registration.Item2;
                return true;
            }

            kind = default;
            variant = 0;
            return false;
        }
        private GeometryConstructionDescriptor _pendingGeometryConstructionDescriptor;

        private GeometryConstructionDescriptor _selectedGeometryConstructionDescriptor;
        private StrokeCollection _selectedGeometryConstructionStrokes;
        private readonly List<Thumb> _geometryConstructionHandleThumbs = new List<Thumb>();

        private StrokeCollection _geometryConstructionDragOriginalStrokes;
        private StrokeCollection _geometryConstructionDragCurrentStrokes;
        private GeometryConstructionDescriptor _geometryConstructionDragDescriptor;

        internal async void BeginGeometryConstruction(GeometryConstructionKind kind, int variant = 0)
        {
            if (TryBlockFrozenPageMutation("参数化几何构图")) return;
            if (inkCanvas == null || !await CheckIsDrawingShapesInMultiTouchMode()) return;

            ClearAllSelection();
            _activeGeometryConstructionKind = kind;
            _activeGeometryConstructionVariant = variant;
            _pendingGeometryConstructionDescriptor = null;
            _selectedGeometryConstructionDescriptor = null;
            _selectedGeometryConstructionStrokes = null;
            ClearGeometryConstructionHandleOverlay();

            forcePointEraser = false;
            DisableEraserOverlay();
            forceEraser = true;
            drawingShapeMode = 26;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        private void CompleteGeometryConstructionCreation(
            StrokeCollection strokes, GeometryConstructionDescriptor descriptor)
        {
            if (inkCanvas == null || strokes == null || strokes.Count == 0 || descriptor == null) return;

            _selectedGeometryConstructionDescriptor = descriptor.Clone();
            _selectedGeometryConstructionStrokes = new StrokeCollection(strokes);
            _selectedElements?.Clear();
            currentSelectedElement = null;

            try
            {
                isProgramChangeStrokeSelection = true;
                inkCanvas.EditingMode = InkCanvasEditingMode.Select;
                inkCanvas.Select(strokes);
            }
            finally
            {
                isProgramChangeStrokeSelection = false;
            }

            UpdateGeometryConstructionHandleOverlay(strokes, descriptor);
            UpdateSelectionDisplay();
            SetGeometryConstructionSelectionInputMode(true);
            MarkCurrentPageInkChanged();
        }

        /// <summary>
        /// Expand a partial hit on one compound construction to its complete object.
        /// Multi-object lasso selections are intentionally left as ordinary selections.
        /// </summary>
        private StrokeCollection ResolveGeometryConstructionSelection(
            StrokeCollection selectedStrokes, out GeometryConstructionDescriptor descriptor)
        {
            descriptor = null;
            if (selectedStrokes == null || selectedStrokes.Count == 0) return selectedStrokes;

            var objectIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (Stroke stroke in selectedStrokes)
            {
                if (!GeometryConstructionStroke.TryRead(stroke, out var item))
                    return selectedStrokes;
                objectIds.Add(item.ObjectId);
                if (objectIds.Count > 1) return selectedStrokes;
                descriptor = item;
            }

            if (descriptor == null) return selectedStrokes;
            var complete = GeometryConstructionStroke.FindObject(inkCanvas.Strokes, descriptor.ObjectId);
            if (complete.Count == 0) return selectedStrokes;

            bool isComplete = complete.Count == selectedStrokes.Count &&
                              complete.All(stroke => selectedStrokes.Contains(stroke));
            if (!isComplete)
            {
                try
                {
                    isProgramChangeStrokeSelection = true;
                    inkCanvas.Select(complete);
                }
                finally
                {
                    isProgramChangeStrokeSelection = false;
                }
            }

            return complete;
        }

        private void UpdateGeometryConstructionHandleOverlay(
            StrokeCollection selectedStrokes, GeometryConstructionDescriptor knownDescriptor = null)
        {
            if (GeometryConstructionHandleOverlay == null || inkCanvas == null) return;

            GeometryConstructionDescriptor descriptor = knownDescriptor;
            if (descriptor == null && selectedStrokes != null && selectedStrokes.Count > 0)
            {
                selectedStrokes = ResolveGeometryConstructionSelection(selectedStrokes, out descriptor);
            }

            if (descriptor == null)
            {
                ClearGeometryConstructionHandleOverlay();
                return;
            }

            var complete = GeometryConstructionStroke.FindObject(inkCanvas.Strokes, descriptor.ObjectId);
            if (complete.Count == 0)
            {
                ClearGeometryConstructionHandleOverlay();
                return;
            }

            _selectedGeometryConstructionDescriptor = descriptor.Clone();
            _selectedGeometryConstructionStrokes = complete;
            GeometryConstructionHandleOverlay.Children.Clear();
            _geometryConstructionHandleThumbs.Clear();

            Point[] handles = descriptor.GetHandlePoints();
            for (int i = 0; i < handles.Length; i++)
            {
                int handleIndex = i;
                var thumb = CreateGeometryConstructionThumb(handleIndex, descriptor.Kind);
                thumb.DragStarted += (sender, args) => BeginGeometryConstructionHandleDrag(handleIndex);
                thumb.DragDelta += (sender, args) => UpdateGeometryConstructionHandleDrag(handleIndex);
                thumb.DragCompleted += (sender, args) => CompleteGeometryConstructionHandleDrag(args);
                GeometryConstructionHandleOverlay.Children.Add(thumb);
                _geometryConstructionHandleThumbs.Add(thumb);
            }

            PositionGeometryConstructionHandles(descriptor);
        }

        private Thumb CreateGeometryConstructionThumb(int index, GeometryConstructionKind kind)
        {
            var ellipse = new FrameworkElementFactory(typeof(Ellipse));
            ellipse.SetValue(Shape.FillProperty, Brushes.White);
            ellipse.SetValue(Shape.StrokeProperty, new SolidColorBrush(Color.FromRgb(0x16, 0x78, 0xD3)));
            ellipse.SetValue(Shape.StrokeThicknessProperty, 2.5d);
            var template = new ControlTemplate(typeof(Thumb)) { VisualTree = ellipse };

            return new Thumb
            {
                Width = 20,
                Height = 20,
                Cursor = Cursors.SizeAll,
                Focusable = true,
                ToolTip = GetGeometryConstructionHandleName(kind, index),
                Template = template
            };
        }

        private static string GetGeometryConstructionHandleName(GeometryConstructionKind kind, int index)
        {
            switch (kind)
            {
                case GeometryConstructionKind.Coordinate2D:
                case GeometryConstructionKind.Coordinate3D:
                    return index == 0 ? "坐标原点" : index == 1 ? "X 轴端点" : index == 2 ? "Y 轴端点" : "Z 轴端点";
                case GeometryConstructionKind.Sine:
                case GeometryConstructionKind.Cosine:
                case GeometryConstructionKind.Tangent:
                    return index == 0 ? "函数原点" : index == 1 ? "周期/范围端点" : "振幅控制点";
                case GeometryConstructionKind.Ellipse:
                    return index == 0 ? "椭圆中心" : index == 1 ? "长轴端点" : "焦点控制点";
                case GeometryConstructionKind.Parabola:
                    return index == 0 ? "抛物线顶点" : "焦点";
                case GeometryConstructionKind.Hyperbola:
                    return index == 0 ? "双曲线中心" : index == 1 ? "顶点" : "共轭轴端点";
                case GeometryConstructionKind.Cylinder:
                case GeometryConstructionKind.Cone:
                    return index == 0 ? "底面中心" : index == 1 ? "底面半径点" : "高度/顶点";
                case GeometryConstructionKind.Frustum:
                    return index == 0 ? "下底面中心" : index == 1 ? "下底面半径点" : index == 2 ? "上底面中心" : "上底面半径点";
                case GeometryConstructionKind.Sphere:
                    return index == 0 ? "球心" : "球面半径点";
                case GeometryConstructionKind.Prism:
                case GeometryConstructionKind.Pyramid:
                    return index == 0 ? "底面中心" : index == 1 ? "底面半径点" : "顶面中心/锥顶";
                case GeometryConstructionKind.Box:
                    return index == 0 ? "长方体原点" : index == 1 ? "X 轴顶点" : index == 2 ? "Y 轴顶点" : "Z 轴顶点";
                default:
                    return "几何控制点 " + (index + 1);
            }
        }

        private void PositionGeometryConstructionHandles(GeometryConstructionDescriptor descriptor)
        {
            if (GeometryConstructionHandleOverlay == null || inkCanvas == null) return;
            Point[] points = descriptor?.GetHandlePoints() ?? Array.Empty<Point>();

            int count = Math.Min(points.Length, _geometryConstructionHandleThumbs.Count);
            for (int i = 0; i < count; i++)
            {
                Point position = inkCanvas.TranslatePoint(points[i], GeometryConstructionHandleOverlay);
                WpfCanvas.SetLeft(_geometryConstructionHandleThumbs[i], position.X - 10);
                WpfCanvas.SetTop(_geometryConstructionHandleThumbs[i], position.Y - 10);
            }
        }

        private void SetGeometryConstructionSelectionInputMode(bool geometrySelected)
        {
            // Keep the existing selection overlay interactive for compound geometry too.
            // It owns the standard move/resize/rotate controls; the parameter handles are
            // layered above it (ZIndex 1001) and continue to receive input on their hit areas.
            // The selection cover must remain transparent to input so it cannot block either
            // the InkCanvas selection adorner or the parameter handles.
            if (ImageSelectionOverlay != null)
                ImageSelectionOverlay.IsHitTestVisible = true;
            if (GridInkCanvasSelectionCover != null)
                GridInkCanvasSelectionCover.IsHitTestVisible = false;
        }

        private void ClearGeometryConstructionHandleOverlay()
        {
            SetGeometryConstructionSelectionInputMode(false);
            if (GeometryConstructionHandleOverlay != null)
                GeometryConstructionHandleOverlay.Children.Clear();
            _geometryConstructionHandleThumbs.Clear();
            _selectedGeometryConstructionDescriptor = null;
            _selectedGeometryConstructionStrokes = null;
        }

        private void BeginGeometryConstructionHandleDrag(int handleIndex)
        {
            if (inkCanvas == null || _selectedGeometryConstructionDescriptor == null ||
                _selectedGeometryConstructionStrokes == null ||
                _selectedGeometryConstructionStrokes.Count == 0)
                return;

            _geometryConstructionDragOriginalStrokes = GeometryConstructionStroke.FindObject(
                inkCanvas.Strokes, _selectedGeometryConstructionDescriptor.ObjectId);
            if (_geometryConstructionDragOriginalStrokes.Count == 0) return;

            _geometryConstructionDragCurrentStrokes = _geometryConstructionDragOriginalStrokes;
            _geometryConstructionDragDescriptor = _selectedGeometryConstructionDescriptor.Clone();
        }

        private void UpdateGeometryConstructionHandleDrag(int handleIndex)
        {
            if (_geometryConstructionDragDescriptor == null ||
                _geometryConstructionDragOriginalStrokes == null ||
                _geometryConstructionDragOriginalStrokes.Count == 0 ||
                _geometryConstructionDragCurrentStrokes == null)
                return;

            Point position = Mouse.GetPosition(inkCanvas);
            var descriptor = _geometryConstructionDragDescriptor.Clone();
            if (handleIndex > 0 &&
                (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift)))
            {
                Point anchor = descriptor.GetHandlePoints()[0];
                Vector offset = position - anchor;
                if (offset.Length > 0.001)
                {
                    double angle = Math.Atan2(offset.Y, offset.X);
                    double step = Math.PI / 12; // 15 degree snapping
                    angle = Math.Round(angle / step) * step;
                    position = anchor + new Vector(Math.Cos(angle), Math.Sin(angle)) * offset.Length;
                }
            }
            descriptor.SetHandle(handleIndex, position);

            var source = _geometryConstructionDragOriginalStrokes[0];
            var replacement = GeometryConstructionStroke.Build(descriptor, source.DrawingAttributes);
            if (replacement.Count == 0) return;

            foreach (Stroke stroke in replacement)
            {
                var style = stroke.DrawingAttributes;
                UInk.UInkConversion.SetLogicalPenKind(stroke,
                    style.IsHighlighter || style.StylusTip == StylusTip.Rectangle);
            }

            foreach (Stroke previous in new StrokeCollection(_geometryConstructionDragCurrentStrokes))
            {
                if (inkCanvas.Strokes.Contains(previous))
                    inkCanvas.Strokes.Remove(previous);
            }
            inkCanvas.Strokes.Add(replacement);
            _geometryConstructionDragCurrentStrokes = replacement;
            _geometryConstructionDragDescriptor = descriptor;
            _selectedGeometryConstructionDescriptor = descriptor.Clone();
            _selectedGeometryConstructionStrokes = replacement;

            try
            {
                isProgramChangeStrokeSelection = true;
                inkCanvas.Select(replacement);
            }
            finally
            {
                isProgramChangeStrokeSelection = false;
            }

            PositionGeometryConstructionHandles(descriptor);
        }

        private void CompleteGeometryConstructionHandleDrag(DragCompletedEventArgs args)
        {
            if (_geometryConstructionDragOriginalStrokes == null ||
                _geometryConstructionDragCurrentStrokes == null)
                return;

            if (args.Canceled)
            {
                foreach (Stroke current in new StrokeCollection(_geometryConstructionDragCurrentStrokes))
                {
                    if (inkCanvas.Strokes.Contains(current))
                        inkCanvas.Strokes.Remove(current);
                }
                inkCanvas.Strokes.Add(_geometryConstructionDragOriginalStrokes);
                _selectedGeometryConstructionStrokes = _geometryConstructionDragOriginalStrokes;
                GeometryConstructionStroke.TryRead(_geometryConstructionDragOriginalStrokes[0],
                    out _selectedGeometryConstructionDescriptor);

                try
                {
                    isProgramChangeStrokeSelection = true;
                    inkCanvas.Select(_geometryConstructionDragOriginalStrokes);
                }
                finally
                {
                    isProgramChangeStrokeSelection = false;
                }
            }
            else if (!ReferenceEquals(_geometryConstructionDragOriginalStrokes,
                         _geometryConstructionDragCurrentStrokes))
            {
                timeMachine.CommitStrokeShapeHistory(
                    _geometryConstructionDragOriginalStrokes, _geometryConstructionDragCurrentStrokes);
                MarkCurrentPageInkChanged();
            }

            _geometryConstructionDragOriginalStrokes = null;
            _geometryConstructionDragCurrentStrokes = null;
            _geometryConstructionDragDescriptor = null;

            if (_selectedGeometryConstructionDescriptor != null)
                UpdateGeometryConstructionHandleOverlay(
                    _selectedGeometryConstructionStrokes, _selectedGeometryConstructionDescriptor);
            UpdateSelectionDisplay();
        }
    }
}
