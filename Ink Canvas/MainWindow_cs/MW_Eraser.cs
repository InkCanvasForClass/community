using Ink_Canvas.Properties;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        // 橡皮擦系统核心变量
        public bool isUsingGeometryEraser = false;
        private IncrementalStrokeHitTester hitTester = null;

        public double eraserWidth = 64;
        public bool isEraserCircleShape = false;
        public bool isUsingStrokesEraser = false;
        private bool _secAgentStrokeEraseActive;
        private readonly Dictionary<FrameworkElement, string> _secAgentEraseInitialStates = new();

        private Matrix scaleMatrix = new Matrix();

        // 橡皮擦覆盖层相关控件
        private System.Windows.Controls.Canvas eraserOverlayCanvas;
        private Image eraserFeedback;
        private TranslateTransform eraserFeedbackTranslateTransform;

        /// <summary>
        /// 橡皮擦覆盖层加载事件处理
        /// </summary>
        private void EraserOverlayCanvas_Loaded(object sender, RoutedEventArgs e)
        {
            var canvas = (System.Windows.Controls.Canvas)sender;
            eraserOverlayCanvas = canvas;

            // d:Visibility is design-time only.  Before this was set explicitly, the
            // overlay was Visible from the first frame even though the eraser was not
            // active; that full-window visual layer made startup hit testing dependent on
            // the first tool/settings action.  Keep it completely inert until enabled.
            canvas.IsHitTestVisible = false;
            canvas.Visibility = Visibility.Collapsed;

            // 获取橡皮擦反馈控件
            eraserFeedback = FindName("EraserFeedback") as Image;
            if (eraserFeedback != null)
            {
                eraserFeedbackTranslateTransform = eraserFeedback.RenderTransform as TranslateTransform;
            }

            // 绑定事件处理
            canvas.StylusDown += ((o, args) =>
            {
                if (args.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus) canvas.CaptureStylus();
                EraserOverlay_PointerDown(sender);
            });
            canvas.StylusUp += ((o, args) =>
            {
                if (args.StylusDevice.TabletDevice.Type == TabletDeviceType.Stylus) canvas.ReleaseStylusCapture();
                EraserOverlay_PointerUp(sender);
            });
            canvas.StylusMove += ((o, args) =>
            {
                EraserOverlay_PointerMove(sender, args.GetPosition(inkCanvas));
            });
            canvas.MouseDown += ((o, args) =>
            {
                canvas.CaptureMouse();
                EraserOverlay_PointerDown(sender);
            });
            canvas.MouseUp += ((o, args) =>
            {
                canvas.ReleaseMouseCapture();
                EraserOverlay_PointerUp(sender);
            });
            canvas.MouseMove += ((o, args) =>
            {
                EraserOverlay_PointerMove(sender, args.GetPosition(inkCanvas));
            });

            // 设置橡皮擦样式
            UpdateEraserStyle();
        }

        /// <summary>
        /// 更新橡皮擦样式
        /// </summary>
        private void UpdateEraserStyle()
        {
            if (eraserFeedback == null) return;

            // 根据橡皮擦形状选择对应的图像资源
            string resourceKey = isEraserCircleShape ? "EllipseEraserImageSource" : "RectangleEraserImageSource";
            var imageSource = TryFindResource(resourceKey) as DrawingImage;

            if (imageSource != null)
            {
                eraserFeedback.Source = imageSource;
            }
        }

        /// <summary>
        /// 橡皮擦按下事件处理
        /// </summary>
        private StylusShape CreateGeometryEraserShape()
        {
            double height = isPalmEraserActive ? _palmHeight
                : isEraserCircleShape ? eraserWidth : eraserWidth * 56 / 38;
            return isEraserCircleShape
                ? new EllipseStylusShape(eraserWidth, height)
                : new RectangleStylusShape(eraserWidth, height);
        }

        private void EraserOverlay_PointerDown(object sender)
        {
            _secAgentEraseInitialStates?.Clear();
            if (currentSelectedElement != null)
            {
                currentSelectedElement.ReleaseMouseCapture();
                UnselectElement(currentSelectedElement);
                currentSelectedElement = null;
            }
            if (TryBlockFrozenPageMutation("擦除冻结页面")) return;
            if (isUsingGeometryEraser) return;

            // 锁定
            isUsingGeometryEraser = true;

            // 计算高度
            var _h = isPalmEraserActive ? _palmHeight
                : isEraserCircleShape ? eraserWidth : eraserWidth * 56 / 38;

            // 初始化碰撞检测器
            hitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
            hitTester.StrokeHit += EraserGeometry_StrokeHit;

            // 计算缩放矩阵
            var scaleX = eraserWidth / 38;
            var scaleY = _h / 56;
            scaleMatrix = new Matrix();
            scaleMatrix.ScaleAt(scaleX, scaleY, 0, 0);

            // 设置橡皮擦反馈大小
            if (eraserFeedback != null)
            {
                eraserFeedback.Width = isPalmEraserActive ? eraserWidth : Math.Max(eraserWidth, 10);
                eraserFeedback.Height = _h;
                eraserFeedback.Measure(new Size(Double.PositiveInfinity, Double.PositiveInfinity));
                eraserFeedback.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 橡皮擦抬起事件处理
        /// </summary>
        private void EraserOverlay_PointerUp(object sender)
        {
            if (!isUsingGeometryEraser) return;

            // 解锁
            isUsingGeometryEraser = false;

            // 释放捕获
            ((UIElement)sender).ReleaseMouseCapture();
            ((UIElement)sender).ReleaseStylusCapture();
            ((UIElement)sender).ReleaseAllTouchCaptures();

            // 隐藏橡皮擦反馈
            if (eraserFeedback != null)
            {
                eraserFeedback.Visibility = Visibility.Collapsed;
            }

            // 结束碰撞检测
            if (hitTester != null)
            {
                hitTester.EndHitTesting();
                hitTester = null;
                CommitPendingSecAgentEraseHistory();
            }

            // 提交橡皮擦历史记录
            CommitPendingSecAgentEraseHistory();
            CommitPendingGeometryEraseHistory();

            // 橡皮擦自动切换回批注
            HandleEraserOperationEnded();
        }

        private void CommitPendingGeometryEraseHistory()
        {
            if (ReplacedStroke == null && AddedStroke == null) return;

            timeMachine.CommitStrokeEraseHistory(ReplacedStroke, AddedStroke);
            MarkCurrentPageInkChanged();
            AddedStroke = null;
            ReplacedStroke = null;
        }

        /// <summary>
        /// 橡皮擦移动事件处理
        /// </summary>
        private void EraserOverlay_PointerMove(object sender, Point pt)
        {
            if (TryBlockFrozenPageMutation("擦除冻结页面")) return;
            if (!isUsingGeometryEraser) return;

            EraseSecAgentSceneElementsAt(pt);

            if (isUsingStrokesEraser)
            {
                // 笔画橡皮擦模式
                var _filtered = inkCanvas.Strokes.HitTest(pt).Where(stroke => !stroke.ContainsPropertyData(FrozenStrokePropertyGuid));
                var filtered = _filtered as Stroke[] ?? _filtered.ToArray();
                if (!filtered.Any()) return;
                inkCanvas.Strokes.Remove(new StrokeCollection(filtered));
            }
            else
            {
                // 几何橡皮擦模式
                // 显示橡皮擦反馈
                if (eraserFeedback != null && eraserFeedback.Visibility == Visibility.Collapsed)
                {
                    eraserFeedback.Visibility = Visibility.Visible;
                }

                // 更新橡皮擦位置：控件折叠或刚改尺寸时 ActualWidth/ActualHeight 可能仍是 0/旧值，
                // 直接用它居中会让图标从触点向下偏移。优先用显式设置的 Width/Height。
                if (eraserFeedbackTranslateTransform != null)
                {
                    double feedbackWidth = eraserFeedback.Width;
                    double feedbackHeight = eraserFeedback.Height;
                    if (!(feedbackWidth > 0)) feedbackWidth = eraserFeedback.ActualWidth;
                    if (!(feedbackHeight > 0)) feedbackHeight = eraserFeedback.ActualHeight;
                    if (feedbackWidth > 0) eraserFeedbackTranslateTransform.X = pt.X - feedbackWidth / 2;
                    if (feedbackHeight > 0) eraserFeedbackTranslateTransform.Y = pt.Y - feedbackHeight / 2;
                }

                // 添加点到碰撞检测器
                if (hitTester != null)
                {
                    hitTester.AddPoint(pt);
                }
            }
        }

        /// <summary>
        /// Editable SVG scenes are represented as ordinary InkCanvas children rather than ink strokes.
        /// Apply the same eraser footprint to them, deleting only the independently inserted row/line/shape hit.
        /// </summary>
        private void EraseSecAgentSceneElementsAt(Point point)
        {
            if (inkCanvas == null) return;
            var halfWidth = Math.Max(5, eraserWidth / 2);
            var halfHeight = isEraserCircleShape ? halfWidth : Math.Max(5, eraserWidth * 56 / 38 / 2);
            var eraserBounds = new Rect(point.X - halfWidth, point.Y - halfHeight, halfWidth * 2, halfHeight * 2);
            var candidates = EnumerateSecAgentEditableSceneElements()
                .Where(element => IsSecAgentSceneHit(element, point, eraserBounds))
                .ToArray();
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
            {
                foreach (var candidate in candidates)
                {
                    EraseSecAgentSceneArea(candidate, eraserBounds);
                }
                return;
            }

            RemoveSecAgentSceneElements(candidates, true);
        }

        private bool EraseSecAgentSceneArea(FrameworkElement element, Rect canvasRectangle)
        {
            try
            {
                var owner = GetSecAgentHistoryOwner(element);
                string before = null;
                var firstOwnerEdit = owner != null && !_secAgentEraseInitialStates.TryGetValue(owner, out before);
                if (firstOwnerEdit)
                {
                    before = ReadSecAgentState(owner);
                    if (!string.IsNullOrWhiteSpace(before))
                        _secAgentEraseInitialStates[owner] = before;
                }
                var inverse = element.TransformToAncestor(inkCanvas).Inverse;
                if (inverse is null) return false;
                var localRectangle = inverse.TransformBounds(canvasRectangle);
                var method = element.GetType().GetMethod("EraseLocalRect", new[] { typeof(Rect), typeof(double) });
                if (method is null)
                {
                    return false;
                }
                if (method.Invoke(element, new object[] { localRectangle, 4d }) is not bool changed || !changed)
                {
                    // Area erasing is allowed to make no change when the transformed
                    // rectangle only overlaps the element's coarse bounds. Never turn this
                    // into whole-row deletion; that semantic belongs to line erasing.
                    return false;
                }

                var hasContent = element.GetType().GetProperty("HasVisualContent")?.GetValue(element) is bool value && value;
                if (!hasContent)
                    RemoveSecAgentSceneElements(new[] { element }, false);
                else
                    MarkCurrentPageInkChanged();
                return true;
            }
            catch
            {
                return false;
            }
        }

        private void CommitPendingSecAgentEraseHistory()
        {
            if (_secAgentEraseInitialStates == null) return;
            foreach (var pair in _secAgentEraseInitialStates.ToArray())
            {
                var after = ReadSecAgentState(pair.Key);
                if (!string.IsNullOrWhiteSpace(after) && !string.Equals(pair.Value, after, StringComparison.Ordinal))
                    timeMachine.CommitElementEditHistory(pair.Key, pair.Value, after);

                // Group serialization materializes deferred partial erases. Remove an empty
                // group only after its final serialized state has been captured for undo.
                if (IsSecAgentEditableSceneGroup(pair.Key) && !HasSecAgentSceneElements(pair.Key))
                    RemoveSecAgentSceneElements(new[] { pair.Key }, false);
            }
            _secAgentEraseInitialStates.Clear();
        }

        private FrameworkElement GetSecAgentHistoryOwner(FrameworkElement element)
        {
            DependencyObject current = element;
            while (current != null)
            {
                if (current is FrameworkElement framework && IsSecAgentEditableSceneGroup(framework))
                    return framework;
                current = VisualTreeHelper.GetParent(current);
            }
            return element;
        }

        private static string ReadSecAgentState(FrameworkElement element)
        {
            if (element == null) return null;
            var materialize = element.GetType().GetMethod("CommitPendingAreaErase", Type.EmptyTypes);
            materialize?.Invoke(element, null);
            var property = element.GetType().GetProperty("SerializedScene")
                ?? element.GetType().GetProperty("SerializedElement");
            return property?.GetValue(element) as string;
        }

        /// <summary>
        /// The built-in EraseByStroke path only knows about InkCanvas.Strokes and never sees
        /// SvgSceneElement children. These hooks mirror that mode for inserted SVG paths.
        /// </summary>
        internal bool BeginSecAgentStrokeErase(Point point)
        {
            if (inkCanvas?.EditingMode != InkCanvasEditingMode.EraseByStroke) return false;
            _secAgentStrokeEraseActive = true;
            var erased = EraseSecAgentSceneElementAtPoint(point);
            return erased;
        }

        internal bool MoveSecAgentStrokeErase(Point point)
        {
            if (!_secAgentStrokeEraseActive) return false;
            var erased = EraseSecAgentSceneElementAtPoint(point);
            return erased;
        }

        internal void EndSecAgentStrokeErase()
        {
            _secAgentStrokeEraseActive = false;
        }

        private bool EraseSecAgentSceneElementAtPoint(Point point)
        {
            var targets = inkCanvas is null ? null : EnumerateSecAgentEditableSceneElements()
                .Where(element => IsSecAgentScenePointHit(element, point))
                .ToArray();
            if (targets is null || targets.Length == 0) return false;

            // Keep grouped SVG items as one serialized edit. Recording a child removal as a
            // normal top-level ElementInsert history would restore that child outside its
            // SvgSceneGroup on undo, especially when the last child also removes the group.
            var groupedTargets = targets
                .Select(element => new { Element = element, Group = FindSecAgentSceneGroup(element) })
                .Where(item => item.Group != null)
                .GroupBy(item => item.Group)
                .ToArray();
            var groupedStates = groupedTargets
                .Select(group => new
                {
                    Group = group.Key,
                    Before = ReadSecAgentState(group.Key),
                    Elements = group.Select(item => item.Element).ToArray()
                })
                .Where(item => !string.IsNullOrWhiteSpace(item.Before))
                .ToArray();

            var directTargets = targets
                .Where(element => FindSecAgentSceneGroup(element) == null)
                .ToArray();
            RemoveSecAgentSceneElements(directTargets, true);
            foreach (var groupedState in groupedStates)
                RemoveSecAgentSceneElements(groupedState.Elements, false);

            foreach (var groupedState in groupedStates)
            {
                var after = ReadSecAgentState(groupedState.Group);
                if (!string.IsNullOrWhiteSpace(after))
                    timeMachine.CommitElementEditHistory(groupedState.Group, groupedState.Before, after);
            }
            return true;
        }

        private bool IsSecAgentScenePointHit(FrameworkElement element, Point canvasPoint)
        {
            try
            {
                var inverse = element.TransformToAncestor(inkCanvas).Inverse;
                if (inverse is not null)
                {
                    var localPoint = inverse.Transform(canvasPoint);
                    if (InvokeSceneHitTest(element, localPoint, 4d))
                        return true;
                    if (IsSecAgentSceneLocalBoundsHit(element, localPoint, 4d))
                    {
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                // Use the conservative bounds fallback while an element is being laid out.
            }
            return GetSceneElementBounds(element).Contains(canvasPoint);
        }

        private static bool IsSecAgentEditableSceneElement(FrameworkElement element)
        {
            var type = element?.GetType();
            var name = element?.Name;
            return string.Equals(type?.FullName, "Ink_Canvas.SecAgent.Plugin.SvgSceneElement", StringComparison.Ordinal)
                || string.Equals(type?.Name, "SvgSceneElement", StringComparison.Ordinal)
                || (name?.StartsWith("svgscene_", StringComparison.OrdinalIgnoreCase) == true
                    && !name.StartsWith("svgscene_group_", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsSecAgentEditableSceneGroup(FrameworkElement element)
        {
            var type = element?.GetType();
            return string.Equals(type?.FullName, "Ink_Canvas.SecAgent.Plugin.SvgSceneGroup", StringComparison.Ordinal)
                || string.Equals(type?.Name, "SvgSceneGroup", StringComparison.Ordinal)
                || element?.Name?.StartsWith("svgscene_group_", StringComparison.OrdinalIgnoreCase) == true;
        }

        internal bool HasSecAgentSceneElementsOnCanvas()
        {
            return inkCanvas != null && inkCanvas.Children.OfType<FrameworkElement>()
                .Any(element => IsSecAgentEditableSceneElement(element) || IsSecAgentEditableSceneGroup(element));
        }

        private static FrameworkElement FindSecAgentSceneGroup(FrameworkElement element)
        {
            DependencyObject current = element;
            while (current != null)
            {
                if (current is FrameworkElement framework && IsSecAgentEditableSceneGroup(framework))
                    return framework;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private static bool HasSecAgentSceneElements(FrameworkElement group)
        {
            if (group == null) return false;
            var method = group.GetType().GetMethod("GetSceneElements", Type.EmptyTypes);
            if (method?.Invoke(group, null) is not System.Collections.IEnumerable children)
                return false;

            foreach (var child in children)
                if (child is FrameworkElement framework && IsSecAgentEditableSceneElement(framework))
                    return true;
            return false;
        }

        private IEnumerable<FrameworkElement> EnumerateSecAgentEditableSceneElements()
        {
            if (inkCanvas == null) yield break;
            foreach (var child in inkCanvas.Children.OfType<FrameworkElement>())
            {
                if (IsSecAgentEditableSceneElement(child))
                {
                    yield return child;
                    continue;
                }

                if (!IsSecAgentEditableSceneGroup(child)) continue;
                var method = child.GetType().GetMethod("GetSceneElements", Type.EmptyTypes);
                if (method?.Invoke(child, null) is not System.Collections.IEnumerable nested) continue;
                foreach (var item in nested)
                    if (item is FrameworkElement element && IsSecAgentEditableSceneElement(element))
                        yield return element;
            }
        }

        private bool IsSecAgentSceneHit(FrameworkElement element, Point canvasPoint, Rect canvasRect)
        {
            try
            {
                var toCanvas = element.TransformToAncestor(inkCanvas);
                var inverse = toCanvas.Inverse;
                if (inverse is not null)
                {
                    var localPoint = inverse.Transform(canvasPoint);
                    if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                    {
                        if (InvokeSceneHitTest(element, localPoint, 4d))
                            return true;
                        if (IsSecAgentSceneLocalBoundsHit(element, localPoint, 4d))
                        {
                            return true;
                        }
                        return false;
                    }

                    var localRect = inverse.TransformBounds(canvasRect);
                    if (InvokeSceneRectTest(element, localRect, 4d))
                        return true;
                    if (IsSecAgentSceneLocalBoundsHit(element, localRect, 4d))
                    {
                        return true;
                    }
                    return false;
                }
            }
            catch
            {
                // Fall through to the conservative layout-bounds check for elements that are
                // not measured yet or have an unavailable transform during page transitions.
            }
            return canvasRect.IntersectsWith(GetSceneElementBounds(element));
        }

        private static bool InvokeSceneHitTest(FrameworkElement element, Point point, double tolerance)
        {
            var adapter = SceneHitAdapters.GetValue(element, target => new SceneHitAdapter(target));
            if (adapter.Point != null) return adapter.Point(point, tolerance);
            var method = adapter.Metadata.Point;
            return method?.Invoke(element, new object[] { point, tolerance }) is bool result && result;
        }

        private static bool InvokeSceneRectTest(FrameworkElement element, Rect rectangle, double tolerance)
        {
            var adapter = SceneHitAdapters.GetValue(element, target => new SceneHitAdapter(target));
            if (adapter.Rectangle != null) return adapter.Rectangle(rectangle, tolerance);
            var method = adapter.Metadata.Rectangle;
            return method?.Invoke(element, new object[] { rectangle, tolerance }) is bool result && result;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, SceneHitMetadata> SceneHitMethods = new();
        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<FrameworkElement, SceneHitAdapter> SceneHitAdapters = new();
        private sealed class SceneHitAdapter
        {
            internal readonly SceneHitMetadata Metadata;
            internal readonly Func<Point, double, bool> Point;
            internal readonly Func<Rect, double, bool> Rectangle;
            internal SceneHitAdapter(FrameworkElement target)
            {
                Metadata = SceneHitMethods.GetValue(target.GetType(), type => new SceneHitMetadata(type));
                if (Metadata.Point?.ReturnType == typeof(bool))
                    Point = Metadata.Point.IsStatic ? Metadata.Point.CreateDelegate<Func<Point, double, bool>>()
                        : Metadata.Point.CreateDelegate<Func<Point, double, bool>>(target);
                if (Metadata.Rectangle?.ReturnType == typeof(bool))
                    Rectangle = Metadata.Rectangle.IsStatic ? Metadata.Rectangle.CreateDelegate<Func<Rect, double, bool>>()
                        : Metadata.Rectangle.CreateDelegate<Func<Rect, double, bool>>(target);
            }
        }
        private sealed class SceneHitMetadata
        {
            internal readonly System.Reflection.MethodInfo Point;
            internal readonly System.Reflection.MethodInfo Rectangle;
            internal SceneHitMetadata(Type type)
            {
                Point = type.GetMethod("HitTestLocalPoint", new[] { typeof(Point), typeof(double) });
                Rectangle = type.GetMethod("IntersectsLocalRect", new[] { typeof(Rect), typeof(double) });
            }
        }

        private static bool IsSecAgentSceneLocalBoundsHit(FrameworkElement element, Point localPoint, double tolerance)
            => GetSecAgentSceneLocalBounds(element, tolerance).Contains(localPoint);

        private static bool IsSecAgentSceneLocalBoundsHit(FrameworkElement element, Rect localRectangle, double tolerance)
            => !localRectangle.IsEmpty && GetSecAgentSceneLocalBounds(element, tolerance).IntersectsWith(localRectangle);

        private static Rect GetSecAgentSceneLocalBounds(FrameworkElement element, double tolerance)
        {
            var width = element?.ActualWidth > 0 ? element.ActualWidth : element?.Width ?? 0;
            var height = element?.ActualHeight > 0 ? element.ActualHeight : element?.Height ?? 0;
            var bounds = new Rect(0, 0, Math.Max(1, width), Math.Max(1, height));
            bounds.Inflate(Math.Max(0, tolerance), Math.Max(0, tolerance));
            return bounds;
        }

        private void RemoveSecAgentSceneElements(IEnumerable<FrameworkElement> elements, bool recordHistory)
        {
            var targets = elements?.Where(element => element != null).Distinct().ToArray();
            if (targets is null || targets.Length == 0) return;
            foreach (var target in targets)
            {
                var isDirectChild = inkCanvas.Children.Contains(target);
                var parentPanel = target.Parent as Panel;
                var ownerGroup = FindSecAgentSceneGroup(target);
                if (!isDirectChild && parentPanel is null) continue;
                if (ReferenceEquals(currentSelectedElement, target))
                {
                    UnselectElement(currentSelectedElement);
                    currentSelectedElement = null;
                }
                if (recordHistory) timeMachine.CommitElementRemoveHistory(target);
                if (isDirectChild)
                    inkCanvas.Children.Remove(target);
                else
                    parentPanel.Children.Remove(target);

                // A scene element normally lives inside the group's private Canvas, so the
                // immediate parent is not the group itself. Remove the outer group as soon as
                // its last visible child is gone; otherwise an empty transparent hit box would
                // remain on the whiteboard and continue intercepting selection/eraser input.
                if (ownerGroup is not null && !HasSecAgentSceneElements(ownerGroup))
                {
                    if (ReferenceEquals(currentSelectedElement, ownerGroup))
                    {
                        UnselectElement(currentSelectedElement);
                        currentSelectedElement = null;
                    }
                    if (recordHistory) timeMachine.CommitElementRemoveHistory(ownerGroup);
                    if (inkCanvas.Children.Contains(ownerGroup))
                        inkCanvas.Children.Remove(ownerGroup);
                }
            }
            MarkCurrentPageInkChanged();
        }

        /// <summary>
        /// Removes editable SecAgent scene items when the canvas is cleared. These items live in
        /// InkCanvas.Children, so clearing InkCanvas.Strokes alone cannot remove them.
        /// </summary>
        private void ClearSecAgentSceneElements()
        {
            if (inkCanvas == null) return;
            var targets = inkCanvas.Children.OfType<FrameworkElement>()
                .Where(element => IsSecAgentEditableSceneElement(element) || IsSecAgentEditableSceneGroup(element))
                .ToArray();
            RemoveSecAgentSceneElements(targets, false);
            // A selection/host integration can temporarily reparent an inserted item. Remove
            // any remaining direct scene child as a final invariant for toolbar clear actions.
            foreach (var child in inkCanvas.Children.OfType<FrameworkElement>().ToArray())
            {
                if (IsSecAgentEditableSceneElement(child) || IsSecAgentEditableSceneGroup(child))
                    inkCanvas.Children.Remove(child);
            }
        }

        private Rect GetSceneElementBounds(FrameworkElement element)
        {
            var width = !double.IsNaN(element.ActualWidth) && element.ActualWidth > 0 ? element.ActualWidth : element.Width;
            var height = !double.IsNaN(element.ActualHeight) && element.ActualHeight > 0 ? element.ActualHeight : element.Height;
            var localBounds = new Rect(0, 0, Math.Max(1, width), Math.Max(1, height));
            try { return element.TransformToAncestor(inkCanvas).TransformBounds(localBounds); }
            catch
            {
                var left = InkCanvas.GetLeft(element);
                var top = InkCanvas.GetTop(element);
                return new Rect(double.IsNaN(left) ? 0 : left, double.IsNaN(top) ? 0 : top, localBounds.Width, localBounds.Height);
            }
        }

        /// <summary>
        /// 橡皮擦几何碰撞事件处理
        /// </summary>
        private void EraserGeometry_StrokeHit(object sender, StrokeHitEventArgs args)
        {
            StrokeCollection eraseResult = args.GetPointEraseResults();
            StrokeCollection strokesToReplace = new StrokeCollection { args.HitStroke };

            // 过滤锁定的笔画
            var filtered_2replace = strokesToReplace.Where(stroke => !stroke.ContainsPropertyData(FrozenStrokePropertyGuid));
            var filtered2Replace = filtered_2replace as Stroke[] ?? filtered_2replace.ToArray();
            if (!filtered2Replace.Any()) return;

            var filtered_result = eraseResult.Where(stroke => !stroke.ContainsPropertyData(FrozenStrokePropertyGuid));
            var filteredResult = filtered_result as Stroke[] ?? filtered_result.ToArray();

            // 替换或删除笔画
            if (filteredResult.Any())
            {
                inkCanvas.Strokes.Replace(new StrokeCollection(filtered2Replace), new StrokeCollection(filteredResult));
            }
            else
            {
                inkCanvas.Strokes.Remove(new StrokeCollection(filtered2Replace));
            }
        }

        /// <summary>
        /// 启用橡皮擦覆盖层
        /// </summary>
        public void EnableEraserOverlay()
        {
            // An inserted SVG is selected immediately after insertion. Its image-style
            // selection overlay is a sibling above EraserOverlayCanvas and would otherwise
            // consume the pointer before the area eraser can receive it.
            if (currentSelectedElement != null)
            {
                currentSelectedElement.ReleaseMouseCapture();
                UnselectElement(currentSelectedElement);
                currentSelectedElement = null;
            }

            if (eraserOverlayCanvas != null)
            {
                eraserOverlayCanvas.IsHitTestVisible = true;
                eraserOverlayCanvas.Visibility = Visibility.Visible;
            }
        }

        /// <summary>
        /// 禁用橡皮擦覆盖层
        /// </summary>
        public void DisableEraserOverlay()
        {
            if (eraserOverlayCanvas != null)
            {
                eraserOverlayCanvas.ReleaseMouseCapture();
                eraserOverlayCanvas.ReleaseStylusCapture();
                eraserOverlayCanvas.ReleaseAllTouchCaptures();
                eraserOverlayCanvas.IsHitTestVisible = false;
                eraserOverlayCanvas.Visibility = Visibility.Collapsed;
            }

            // 重置橡皮擦状态
            if (isUsingGeometryEraser)
            {
                isUsingGeometryEraser = false;
                if (hitTester != null)
                {
                    hitTester.EndHitTesting();
                    hitTester = null;
                }
            }

            // 隐藏橡皮擦反馈
            if (eraserFeedback != null)
            {
                eraserFeedback.Visibility = Visibility.Collapsed;
            }

            // A tool switch can disable the overlay before PointerUp is delivered. Commit
            // pending SVG scene snapshots here as well, otherwise the visual erase remains
            // but its initial state never enters the undo/redo history.
            var pendingSceneHistoryCount = _secAgentEraseInitialStates?.Count ?? 0;
            if (pendingSceneHistoryCount > 0)
            {
                CommitPendingSecAgentEraseHistory();
            }

            CommitPendingGeometryEraseHistory();
        }

        /// <summary>
        /// 更新橡皮擦尺寸
        /// </summary>
        public void UpdateEraserSize()
        {
            isEraserCircleShape = Settings.Canvas.EraserShapeType == 0;
            eraserWidth = EraserSizeCalculator.GetPresetWidthDip(
                Settings.Canvas.EraserSize,
                isEraserCircleShape);

            // 更新橡皮擦样式
            UpdateEraserStyle();
        }

        /// <summary>
        /// 切换橡皮擦形状
        /// </summary>
        public void ToggleEraserShape()
        {
            isEraserCircleShape = !isEraserCircleShape;
            Settings.Canvas.EraserShapeType = isEraserCircleShape ? 0 : 1;
            UpdateEraserStyle();
        }

        /// <summary>
        /// 切换橡皮擦模式
        /// </summary>
        public void ToggleEraserMode()
        {
            isUsingStrokesEraser = !isUsingStrokesEraser;
        }

        /// <summary>
        /// 应用橡皮擦形状到InkCanvas
        /// </summary>
        public void ApplyAdvancedEraserShape()
        {
            try
            {
                // 更新橡皮擦尺寸
                UpdateEraserSize();

                // 创建橡皮擦形状
                StylusShape eraserShape;
                if (isEraserCircleShape)
                {
                    eraserShape = new EllipseStylusShape(eraserWidth, eraserWidth);
                }
                else
                {
                    var height = eraserWidth * 56 / 38;
                    eraserShape = new RectangleStylusShape(eraserWidth, height);
                }

                // 应用到InkCanvas
                inkCanvas.EraserShape = eraserShape;

                Trace.WriteLine($"Eraser: Applied shape - Size: {eraserWidth}, Circle: {isEraserCircleShape}");
            }
            catch (Exception ex)
            {
                Trace.WriteLine($"Eraser: Error applying shape - {ex.Message}");
            }
        }

        /// <summary>
        /// 获取橡皮擦状态信息
        /// </summary>
        public string GetEraserStatusInfo()
        {
            return $"橡皮擦状态:\n" +
                   $"- 激活: {isUsingGeometryEraser}\n" +
                   $"- 尺寸: {eraserWidth:F1}\n" +
                   $"- 形状: {(isEraserCircleShape ? "圆形" : "矩形")}\n" +
                   $"- 模式: {(isUsingStrokesEraser ? "笔画" : FloatingBarStrings.FloatingBar_Geometry)}";
        }
    }
}
