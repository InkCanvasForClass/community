using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        #region Floating Control

        /// <summary>
        /// 存储最后一次鼠标按下的边界对象
        /// </summary>
        private object lastBorderMouseDownObject;

        /// <summary>
        /// 暂存待插入白板的克隆墨迹（在弹出目标选择菜单期间使用）
        /// </summary>
        private StrokeCollection _pendingInsertStrokes;

        /// <summary>
        /// 处理边界鼠标按下事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 如果发送者是 BoardRandomDrawToolBtn 或 BoardSingleDrawToolBtn，且它们被隐藏，则不处理事件
        /// 否则存储当前鼠标按下的对象
        /// </remarks>
        private void Border_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // 如果发送者是 BoardRandomDrawToolBtn 或 BoardSingleDrawToolBtn，且它们被隐藏，则不处理事件
            if (sender is FrameworkElement element)
            {
                if ((BoardRandomDrawToolBtn != null && element == BoardRandomDrawToolBtn ||
                     BoardSingleDrawToolBtn != null && element == BoardSingleDrawToolBtn) &&
                    element.Visibility != Visibility.Visible)
                {
                    return;
                }
            }

            lastBorderMouseDownObject = sender;
        }

        /// <summary>
        /// 处理墨迹选择克隆鼠标释放事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 只有当鼠标按下和释放的是同一个对象时才处理
        /// 执行墨迹克隆操作并记录日志
        /// </remarks>
        private void BtnStrokeSelectionClone_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("克隆墨迹")) return;

            try
            {
                var strokes = inkCanvas.GetSelectedStrokes();
                if (strokes.Count > 0)
                {
                    // 直接执行克隆操作，与图片克隆保持一致
                    CloneStrokes(strokes);
                    LogHelper.WriteLogToFile($"墨迹克隆完成: {strokes.Count} 个墨迹");
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"墨迹克隆失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void BtnStrokeSelectionCloneToNewBoard_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("克隆墨迹到新页面")) return;

            var strokes = inkCanvas.GetSelectedStrokes();
            inkCanvas.Select(new StrokeCollection());
            CloneStrokesToNewBoard(strokes);
        }

        private void BtnStrokeSelectionInsertToWhiteboard_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("插入墨迹到白板")) return;

            var strokes = inkCanvas.GetSelectedStrokes();
            if (strokes.Count == 0) return;

            // 参考ICA模式：先取消选中，再克隆（确保克隆出的墨迹不携带选中态）
            inkCanvas.Select(new StrokeCollection());
            _pendingInsertStrokes = strokes.Clone();

            // 在发送者附近弹出目标选择菜单
            if (sender is FrameworkElement fe)
            {
                InsertToWhiteboardPopup.PlacementTarget = fe;
                InsertToWhiteboardPopup.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
            }
            InsertToWhiteboardPopup.IsOpen = true;
        }

        /// <summary>
        /// 将暂存的墨迹插入常规白板（当前页面）
        /// 参考ICA的BorderStrokeSelectionCloneToBoardOrNewPage_Click模式
        /// </summary>
        internal void ExecuteInsertStrokesToRegularWhiteboard()
        {
            if (_pendingInsertStrokes == null || _pendingInsertStrokes.Count == 0) return;

            try
            {
                // 确保主画布上没有选中状态（防止选中态渲染污染克隆墨迹）
                inkCanvas.Select(new StrokeCollection());
                HideSelectionDisplay();
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

                if (currentMode != 1)
                {
                    // 从屏幕批注模式切换到白板模式（内部会 save→clear→restore）
                    ImageBlackboard_MouseUp(null, null);
                }

                // 切换模式后，白板画布已就绪，此时加入克隆的墨迹
                inkCanvas.Strokes.Add(_pendingInsertStrokes);
                timeMachine.CommitStrokeUserInputHistory(_pendingInsertStrokes);

                LogHelper.WriteLogToFile($"墨迹插入常规白板完成: {_pendingInsertStrokes.Count} 个墨迹");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"墨迹插入常规白板失败: {ex.Message}", LogHelper.LogType.Error);
            }
            finally
            {
                _pendingInsertStrokes = null;
            }
        }

        /// <summary>
        /// 将暂存的墨迹插入小白板（浮窗）的当前页面
        /// </summary>
        internal void ExecuteInsertStrokesToMiniWhiteboard()
        {
            if (_pendingInsertStrokes == null || _pendingInsertStrokes.Count == 0) return;

            try
            {
                // 确保主画布上没有选中状态
                inkCanvas.Select(new StrokeCollection());
                HideSelectionDisplay();
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

                if (_miniWhiteboardWindow == null || !_miniWhiteboardWindow.IsLoaded)
                {
                    OpenMiniWhiteboard();
                }
                else if (!_miniWhiteboardWindow.IsVisible)
                {
                    _miniWhiteboardWindow.Show();
                    _miniWhiteboardWindow.Activate();
                }

                _miniWhiteboardWindow.InsertStrokes(_pendingInsertStrokes);

                LogHelper.WriteLogToFile($"墨迹插入小白板完成: {_pendingInsertStrokes.Count} 个墨迹");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"墨迹插入小白板失败: {ex.Message}", LogHelper.LogType.Error);
            }
            finally
            {
                _pendingInsertStrokes = null;
            }
        }

        /// <summary>
        /// 处理墨迹选择删除鼠标释放事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 只有当鼠标按下和释放的是同一个对象时才处理
        /// 调用 SymbolIconDelete_MouseUp 方法执行删除操作
        /// </remarks>
        private void BtnStrokeSelectionDelete_Click(object sender, RoutedEventArgs e)
        {
            SymbolIconDelete_MouseUp(sender, null);
        }

        /// <summary>
        /// 处理笔宽减小鼠标释放事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 只有当鼠标按下和释放的是同一个对象时才处理
        /// 调用 ChangeStrokeThickness 方法减小笔宽
        /// </remarks>
        private void GridPenWidthDecrease_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("修改墨迹粗细")) return;
            if (lastBorderMouseDownObject != sender) return;
            ChangeStrokeThickness(0.8);
        }

        /// <summary>
        /// 处理笔宽增大鼠标释放事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 只有当鼠标按下和释放的是同一个对象时才处理
        /// 调用 ChangeStrokeThickness 方法增大笔宽
        /// </remarks>
        private void GridPenWidthIncrease_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("修改墨迹粗细")) return;
            if (lastBorderMouseDownObject != sender) return;
            ChangeStrokeThickness(1.25);
        }

        /// <summary>
        /// 更改选中墨迹的粗细
        /// </summary>
        /// <param name="multipler">缩放倍数</param>
        /// <remarks>
        /// 对选中的每个墨迹应用缩放倍数
        /// 确保新的粗细在允许的范围内
        /// 如果有 DrawingAttributesHistory，则提交历史记录
        /// </remarks>
        private bool _isSyncingStrokeSelectionProperties;

        private void CommitPendingStrokeDrawingAttributesHistory()
        {
            if (DrawingAttributesHistory.Count > 0)
            {
                timeMachine.CommitStrokeDrawingAttributesHistory(DrawingAttributesHistory);
                DrawingAttributesHistory = new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>();
                foreach (var item in DrawingAttributesHistoryFlag)
                {
                    item.Value.Clear();
                }
            }
        }

        private void ChangeStrokeThickness(double multipler)
        {
            if (TryBlockFrozenPageMutation("修改墨迹粗细")) return;
            foreach (var stroke in inkCanvas.GetSelectedStrokes())
            {
                var newWidth = stroke.DrawingAttributes.Width * multipler;
                var newHeight = stroke.DrawingAttributes.Height * multipler;
                if (!(newWidth >= DrawingAttributes.MinWidth) || !(newWidth <= DrawingAttributes.MaxWidth)
                                                              || !(newHeight >= DrawingAttributes.MinHeight) ||
                                                              !(newHeight <= DrawingAttributes.MaxHeight)) continue;
                stroke.DrawingAttributes.Width = newWidth;
                stroke.DrawingAttributes.Height = newHeight;
            }

            CommitPendingStrokeDrawingAttributesHistory();
        }

        /// <summary>
        /// 处理笔宽恢复默认鼠标释放事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 只有当鼠标按下和释放的是同一个对象时才处理
        /// 将选中墨迹的粗细恢复为默认值
        /// </remarks>
        private void BtnStrokeSelectionSizeReset_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("修改墨迹粗细")) return;

            foreach (var stroke in inkCanvas.GetSelectedStrokes())
            {
                stroke.DrawingAttributes.Width = inkCanvas.DefaultDrawingAttributes.Width;
                stroke.DrawingAttributes.Height = inkCanvas.DefaultDrawingAttributes.Height;
            }

            SyncStrokeSelectionPropertiesUI();
            CommitPendingStrokeDrawingAttributesHistory();
        }

        private void BtnStrokeSelectionMore_Click(object sender, RoutedEventArgs e)
        {
            if (BorderStrokeSelectionPropertiesFlyout == null) return;

            var willOpen = BtnStrokeSelectionMore?.IsChecked == true;
            if (willOpen)
            {
                SyncStrokeSelectionPropertiesUI();
                BorderStrokeSelectionPropertiesFlyout.Visibility = Visibility.Visible;
                bool isAbove = updateBorderStrokeSelectionControlLocation();
                AnimateStrokeSelectionPropertiesFlyoutOpen(isAbove);
            }
            else
            {
                HideStrokeSelectionPropertiesFlyout();
            }
        }

        private void AnimateStrokeSelectionPropertiesFlyoutOpen(bool isAbove)
        {
            if (BorderStrokeSelectionPropertiesFlyout == null) return;

            var duration = TimeSpan.FromMilliseconds(167);
            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };

            var opacityAnim = new DoubleAnimation(0, 1, duration) { EasingFunction = easing };
            BorderStrokeSelectionPropertiesFlyout.BeginAnimation(UIElement.OpacityProperty, opacityAnim);

            if (StrokeSelectionFlyoutTranslate != null)
            {
                double startY = isAbove ? 6 : -6;
                var slideAnim = new DoubleAnimation(startY, 0, duration) { EasingFunction = easing };
                StrokeSelectionFlyoutTranslate.BeginAnimation(TranslateTransform.YProperty, slideAnim);
            }
        }

        private void HideStrokeSelectionPropertiesFlyout()
        {
            CommitPendingStrokeDrawingAttributesHistory();
            if (BorderStrokeSelectionPropertiesFlyout != null)
            {
                BorderStrokeSelectionPropertiesFlyout.BeginAnimation(UIElement.OpacityProperty, null);
                BorderStrokeSelectionPropertiesFlyout.Visibility = Visibility.Collapsed;
            }
            if (BtnStrokeSelectionMore != null)
            {
                BtnStrokeSelectionMore.IsChecked = false;
            }
        }

        private void SyncStrokeSelectionPropertiesUI()
        {
            if (inkCanvas == null || BorderStrokeSelectionPropertiesFlyout == null) return;
            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            if (selectedStrokes == null || selectedStrokes.Count == 0) return;

            _isSyncingStrokeSelectionProperties = true;
            try
            {
                var firstColor = selectedStrokes[0].DrawingAttributes.Color;
                bool hasUniformRgb = selectedStrokes.All(s =>
                    s.DrawingAttributes.Color.R == firstColor.R &&
                    s.DrawingAttributes.Color.G == firstColor.G &&
                    s.DrawingAttributes.Color.B == firstColor.B);

                if (PanelStrokeSelectionSwatches != null)
                {
                    foreach (var child in PanelStrokeSelectionSwatches.Children.OfType<Button>())
                    {
                        bool isMatch = false;
                        if (hasUniformRgb && child.Tag is string hex)
                        {
                            var swatchColor = (Color)ColorConverter.ConvertFromString(hex);
                            isMatch = swatchColor.R == firstColor.R &&
                                      swatchColor.G == firstColor.G &&
                                      swatchColor.B == firstColor.B;
                        }

                        if (isMatch)
                        {
                            child.SetResourceReference(Control.BorderBrushProperty, "PrimaryTextBrush");
                        }
                        else
                        {
                            child.BorderBrush = Brushes.Transparent;
                        }
                    }
                }

                double avgWidth = selectedStrokes.Average(s => s.DrawingAttributes.Width);
                double clampedWidth = Math.Max(SliderStrokeSelectionSize.Minimum,
                    Math.Min(SliderStrokeSelectionSize.Maximum, avgWidth));
                if (SliderStrokeSelectionSize != null)
                {
                    SliderStrokeSelectionSize.Value = clampedWidth;
                }
                if (TextStrokeSelectionSizeValue != null)
                {
                    TextStrokeSelectionSizeValue.Text = clampedWidth.ToString("0.0");
                }

                double avgAlpha = selectedStrokes.Average(s => (double)s.DrawingAttributes.Color.A);
                double clampedAlpha = Math.Max(SliderStrokeSelectionOpacity.Minimum,
                    Math.Min(SliderStrokeSelectionOpacity.Maximum, Math.Round(avgAlpha)));
                if (SliderStrokeSelectionOpacity != null)
                {
                    SliderStrokeSelectionOpacity.Value = clampedAlpha;
                }
                if (TextStrokeSelectionOpacityValue != null)
                {
                    TextStrokeSelectionOpacityValue.Text = $"{Math.Round(clampedAlpha * 100.0 / 255.0)}%";
                }
            }
            finally
            {
                _isSyncingStrokeSelectionProperties = false;
            }
        }

        private void StrokeSelectionColorSwatch_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("修改墨迹颜色")) return;
            if (!(sender is Button swatchButton) || !(swatchButton.Tag is string hex)) return;

            var targetRgb = (Color)ColorConverter.ConvertFromString(hex);
            foreach (var stroke in inkCanvas.GetSelectedStrokes())
            {
                byte alpha = stroke.DrawingAttributes.Color.A;
                if (alpha == 0) alpha = 255;
                stroke.DrawingAttributes.Color = Color.FromArgb(alpha, targetRgb.R, targetRgb.G, targetRgb.B);
            }

            SyncStrokeSelectionPropertiesUI();
            CommitPendingStrokeDrawingAttributesHistory();
        }

        private void SliderStrokeSelectionSize_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncingStrokeSelectionProperties || inkCanvas == null) return;
            if (TryBlockFrozenPageMutation("修改墨迹粗细")) return;

            double targetWidth = e.NewValue;
            if (TextStrokeSelectionSizeValue != null)
            {
                TextStrokeSelectionSizeValue.Text = targetWidth.ToString("0.0");
            }

            foreach (var stroke in inkCanvas.GetSelectedStrokes())
            {
                var da = stroke.DrawingAttributes;
                double ratio = da.Width > 0 ? da.Height / da.Width : 1.0;
                double targetHeight = Math.Max(DrawingAttributes.MinHeight,
                    Math.Min(DrawingAttributes.MaxHeight, targetWidth * ratio));
                da.Width = Math.Max(DrawingAttributes.MinWidth,
                    Math.Min(DrawingAttributes.MaxWidth, targetWidth));
                da.Height = targetHeight;
            }
        }

        private void SliderStrokeSelectionOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (_isSyncingStrokeSelectionProperties || inkCanvas == null) return;
            if (TryBlockFrozenPageMutation("修改墨迹透明度")) return;

            byte alpha = (byte)Math.Max(1, Math.Min(255, Math.Round(e.NewValue)));
            if (TextStrokeSelectionOpacityValue != null)
            {
                TextStrokeSelectionOpacityValue.Text = $"{Math.Round(alpha * 100.0 / 255.0)}%";
            }

            foreach (var stroke in inkCanvas.GetSelectedStrokes())
            {
                var c = stroke.DrawingAttributes.Color;
                stroke.DrawingAttributes.Color = Color.FromArgb(alpha, c.R, c.G, c.B);
            }
        }

        private void SliderStrokeSelectionProperty_DragCompleted(object sender, System.Windows.Controls.Primitives.DragCompletedEventArgs e)
        {
            CommitPendingStrokeDrawingAttributesHistory();
        }

        private void SliderStrokeSelectionProperty_PreviewMouseUp(object sender, MouseButtonEventArgs e)
        {
            CommitPendingStrokeDrawingAttributesHistory();
        }

        private void BtnStrokeSelectionOpacityReset_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("修改墨迹透明度")) return;

            foreach (var stroke in inkCanvas.GetSelectedStrokes())
            {
                var c = stroke.DrawingAttributes.Color;
                stroke.DrawingAttributes.Color = Color.FromArgb(255, c.R, c.G, c.B);
            }

            SyncStrokeSelectionPropertiesUI();
            CommitPendingStrokeDrawingAttributesHistory();
        }

        private void ApplySelectedStrokesButtonTransform(Matrix transformMatrix)
        {
            CommitSelectionWheelGesture();
            if (inkCanvas == null || transformMatrix.IsIdentity) return;
            var targetStrokes = inkCanvas.GetSelectedStrokes();
            if (targetStrokes == null || targetStrokes.Count == 0) return;

            var pointHistory = new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>();
            var attrHistory = new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>();
            Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>> geomHistory = null;

            var beforePoints = new Dictionary<Stroke, StylusPointCollection>(targetStrokes.Count);
            var beforeAttrs = new Dictionary<Stroke, DrawingAttributes>(targetStrokes.Count);
            Dictionary<FilledGlyphStroke, Geometry> beforeGeoms = null;

            foreach (var stroke in targetStrokes)
            {
                beforePoints[stroke] = stroke.StylusPoints.Clone();
                beforeAttrs[stroke] = stroke.DrawingAttributes.Clone();
                if (stroke is FilledGlyphStroke glyph && glyph.GlyphGeometry != null)
                {
                    beforeGeoms ??= new Dictionary<FilledGlyphStroke, Geometry>();
                    beforeGeoms[glyph] = glyph.GlyphGeometry;
                }
            }

            bool hasLinear = HasNonIdentityLinearTransform(transformMatrix);
            bool previousApplying = _isApplyingCanvasGesture;
            _isApplyingCanvasGesture = true;
            _gpuInkHost?.BeginBatchUpdate();
            try
            {
                foreach (var stroke in targetStrokes)
                {
                    stroke.Transform(transformMatrix, false);
                    if (hasLinear)
                        TransformStrokeDrawingAttributes(stroke, transformMatrix, beforeAttrs[stroke]);
                }
                UpdateGestureCircleGeometry(targetStrokes);
            }
            finally
            {
                _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                _isApplyingCanvasGesture = previousApplying;
            }

            foreach (var stroke in targetStrokes)
            {
                var afterPts = stroke.StylusPoints.Clone();
                bool ptsChanged = !AreStylusPointsEqual(beforePoints[stroke], afterPts);
                if (ptsChanged)
                {
                    pointHistory[stroke] = Tuple.Create(beforePoints[stroke], afterPts);
                    StrokeInitialHistory[stroke] = afterPts;
                }
                var afterDa = stroke.DrawingAttributes.Clone();
                if (!AreDrawingAttributesEqual(beforeAttrs[stroke], afterDa))
                {
                    attrHistory[stroke] = Tuple.Create(beforeAttrs[stroke], afterDa);
                }
                if (stroke is FilledGlyphStroke glyph
                    && beforeGeoms != null
                    && beforeGeoms.TryGetValue(glyph, out var beforeGeom)
                    && glyph.GlyphGeometry != null
                    && (!ReferenceEquals(beforeGeom, glyph.GlyphGeometry) || ptsChanged))
                {
                    geomHistory ??= new Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>>();
                    geomHistory[glyph] = Tuple.Create(beforeGeom, glyph.GlyphGeometry);
                    StrokeInitialGeometryHistory[glyph] = glyph.GlyphGeometry;
                }
            }

            if (pointHistory.Count > 0 || attrHistory.Count > 0 || geomHistory?.Count > 0)
            {
                timeMachine.CommitStrokeManipulationHistory(
                    pointHistory.Count > 0 ? pointHistory : null,
                    attrHistory.Count > 0 ? attrHistory : null,
                    null,
                    geomHistory);
            }

            CommitPendingStrokeDrawingAttributesHistory();
            ResetOrientedSelectionBox();
            UpdateCompositeSelectionOverlay();
        }

        private void BtnStrokeSelectionFlipHorizontal_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("翻转墨迹")) return;

            var bounds = inkCanvas.GetSelectionBounds();
            var m = new Matrix();
            m.ScaleAt(-1, 1, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            ApplySelectedStrokesButtonTransform(m);
        }

        private void BtnStrokeSelectionFlipVertical_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("翻转墨迹")) return;

            var bounds = inkCanvas.GetSelectionBounds();
            var m = new Matrix();
            m.ScaleAt(1, -1, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            ApplySelectedStrokesButtonTransform(m);
        }

        private void BtnStrokeSelectionRotate45_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("旋转墨迹")) return;

            var bounds = inkCanvas.GetSelectionBounds();
            var m = new Matrix();
            m.RotateAt(45, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            ApplySelectedStrokesButtonTransform(m);
        }

        private void BtnStrokeSelectionRotate90_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("旋转墨迹")) return;

            var bounds = inkCanvas.GetSelectionBounds();
            var m = new Matrix();
            m.RotateAt(90, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            ApplySelectedStrokesButtonTransform(m);
        }

        #endregion

        /// <summary>
        /// 墨迹选择覆盖层鼠标按下状态
        /// </summary>
        private bool isGridInkCanvasSelectionCoverMouseDown;
        /// <summary>
        /// 墨迹拖动状态
        /// </summary>
        private bool isStrokeDragging = false;
        /// <summary>
        /// 墨迹拖动起始点
        /// </summary>
        private Point strokeDragStartPoint;
        /// <summary>
        /// 墨迹选择克隆集合
        /// </summary>
        private StrokeCollection StrokesSelectionClone = new StrokeCollection();

        /// <summary>
        /// 处理墨迹选择覆盖层鼠标按下事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 如果有选中的墨迹，检查点击位置是否在选择框边界内
        /// 如果在边界内，开始拖动墨迹
        /// 如果在边界外，取消选择
        /// </remarks>
        private void GridInkCanvasSelectionCover_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("移动墨迹"))
            {
                e.Handled = true;
                return;
            }

            var clickPoint = e.GetPosition(inkCanvas);
            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            if (selectedStrokes.Count > 0)
            {
                var selectionBounds = inkCanvas.GetSelectionBounds();
                if (selectionBounds.Contains(clickPoint))
                {
                    // A click inside an existing stroke selection belongs to the stroke
                    // drag gesture, even when an SVG scene occupies the same area.
                    isGridInkCanvasSelectionCoverMouseDown = true;
                    isStrokeDragging = true;
                    strokeDragStartPoint = clickPoint;
                    CommitSelectionWheelGesture();
                    PrepareCompositeTransformBaseline();
                    BeginCompositeSelectionPreview();
                    GridInkCanvasSelectionCover.CaptureMouse();
                    GridInkCanvasSelectionCover.Cursor = Cursors.SizeAll;
                    e.Handled = true;
                    return;
                }
            }

            // Only let an SVG scene handle clicks outside the active stroke selection.
            var sceneElement = FindSecAgentSceneElementAtCanvasPoint(clickPoint);
            if (sceneElement != null)
            {
                isGridInkCanvasSelectionCoverMouseDown = false;
                isStrokeDragging = false;
                GridInkCanvasSelectionCover.ReleaseMouseCapture();
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
                Element_MouseLeftButtonDown(sceneElement, e);
                e.Handled = true;
                return;
            }

            isGridInkCanvasSelectionCoverMouseDown = selectedStrokes.Count > 0;
            isStrokeDragging = false;
            if (selectedStrokes.Count > 0)
            {
                // Clicking outside the selection clears the stroke selection.
                inkCanvas.Select(new StrokeCollection());
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
            }

            e.Handled = true;
        }

        /// <summary>
        /// 处理墨迹选择覆盖层鼠标移动事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标事件参数</param>
        /// <remarks>
        /// 如果正在拖动墨迹，执行拖动操作
        /// 如果鼠标在选中区域移动，更新墨迹选中栏位置
        /// </remarks>
        private FrameworkElement FindSecAgentSceneElementAtCanvasPoint(Point canvasPoint)
        {
            if (inkCanvas == null) return null;

            foreach (var child in inkCanvas.Children.OfType<FrameworkElement>().Reverse())
            {
                if (!IsSecAgentEditableSceneElement(child) && !IsSecAgentEditableSceneGroup(child))
                    continue;

                var bounds = GetSceneElementBounds(child);
                if (bounds.Contains(canvasPoint))
                {
                    return child;
                }
            }

            return null;
        }

        private void GridInkCanvasSelectionCover_MouseMove(object sender, MouseEventArgs e)
        {
            if (!isGridInkCanvasSelectionCoverMouseDown) return;

            // 如果正在拖动墨迹，执行拖动操作
            if (isStrokeDragging && GridInkCanvasSelectionCover.IsMouseCaptured)
            {
                var currentPoint = e.GetPosition(inkCanvas);
                var delta = currentPoint - strokeDragStartPoint;
                MoveCompositeSelection(delta);
                strokeDragStartPoint = currentPoint;
            }
            else if (inkCanvas.GetSelectedStrokes().Count > 0)
            {
                // 当鼠标在选中区域移动时，更新墨迹选中栏位置
                updateBorderStrokeSelectionControlLocation();
            }
        }

        /// <summary>
        /// 处理墨迹选择覆盖层鼠标释放事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 结束墨迹拖动
        /// 只有在没有选中墨迹时才隐藏选中栏
        /// </remarks>
        private void GridInkCanvasSelectionCover_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (!isGridInkCanvasSelectionCoverMouseDown) return;

            // 结束墨迹拖动
            if (isStrokeDragging)
            {
                isStrokeDragging = false;
                GridInkCanvasSelectionCover.ReleaseMouseCapture();
                GridInkCanvasSelectionCover.Cursor = Cursors.Arrow;
            }

            isGridInkCanvasSelectionCoverMouseDown = false;

            // 只有在没有选中墨迹时才隐藏选中栏
            if (inkCanvas.GetSelectedStrokes().Count == 0)
            {
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
                HideSelectionDisplay();
            }
            else
            {
                CommitCompositeTransformHistory();
                RefreshStrokeSelectionChrome();
            }
        }

        /// <summary>
        /// 处理选择按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 如果当前是选择模式，检查是否全选
        /// 如果全选，则切换到墨迹模式再切换回选择模式
        /// 如果不是全选，则选择所有有效墨迹
        /// 如果当前不是选择模式，则切换到选择模式
        /// </remarks>
        private void BtnSelect_Click(object sender, RoutedEventArgs e)
        {
            if (IsModeTransitionToolMutationBlocked) return;
            if (TryEnterPresentationElementSelection()) return;

            forceEraser = true;
            drawingShapeMode = 0;
            // 单指套索必须交给 InkCanvas 原生选择状态机。展台下的双指预览手势会在
            // 第二指落下时再临时打开 Manipulation，不能在这里保留单指手势拦截。
            inkCanvas.IsManipulationEnabled = false;
            if (inkCanvas.EditingMode == InkCanvasEditingMode.Select)
            {
                // 视频展台特殊模式下禁用双击/再次点击"选择"全选所有墨迹功能，
                // 避免在展台拖拽/缩放时误触全选弹出庞大选择框
                if (_isVideoPresenterSpecialMode)
                {
                    return;
                }

                if (inkCanvas.GetSelectedStrokes().Count == inkCanvas.Strokes.Count)
                {
                    // 使用集中化的工具模式切换方法
                    SetCurrentToolMode(InkCanvasEditingMode.Ink,
                        () => { SetCurrentToolMode(InkCanvasEditingMode.Select); });
                }
                else
                {
                    var selectedStrokes = new StrokeCollection();
                    foreach (var stroke in inkCanvas.Strokes)
                        if (stroke.GetBounds().Width > 0 && stroke.GetBounds().Height > 0)
                            selectedStrokes.Add(stroke);
                    inkCanvas.Select(selectedStrokes);
                }
            }
            else
            {
                // 使用集中化的工具模式切换方法
                SetCurrentToolMode(InkCanvasEditingMode.Select);
            }
        }

        /// <summary>
        /// 墨迹选择控件宽度
        /// </summary>
        private double BorderStrokeSelectionControlWidth =>
            BorderStrokeSelectionControl != null && BorderStrokeSelectionControl.ActualWidth > 0
                ? BorderStrokeSelectionControl.ActualWidth
                : 290.0;
        /// <summary>
        /// 墨迹选择控件高度
        /// </summary>
        private double BorderStrokeSelectionControlHeight =>
            BorderStrokeSelectionControl != null && BorderStrokeSelectionControl.ActualHeight > 0
                ? BorderStrokeSelectionControl.ActualHeight
                : 48.0;
        /// <summary>
        /// 程序更改墨迹选择状态
        /// </summary>
        private bool isProgramChangeStrokeSelection;

        /// <summary>
        /// 处理墨迹画布选择更改事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">事件参数</param>
        /// <remarks>
        /// 优先检查墨迹选择状态
        /// 如果有墨迹被选中，显示墨迹选择栏和选择框
        /// 如果有图片元素被选中，不显示选择框
        /// 如果没有选中任何内容，隐藏选择框
        /// </remarks>
        private void inkCanvas_SelectionChanged(object sender, EventArgs e)
        {
            if (isProgramChangeStrokeSelection) return;
            if (_isSelectionTwoFingerGestureActive || ImageSelectionOverlay?.IsTouchMoving == true) return;

            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            selectedStrokes = ResolveGeometryConstructionSelection(selectedStrokes, out var geometryDescriptor);
            UpdateGeometryConstructionHandleOverlay(selectedStrokes, geometryDescriptor);
            var rawSelectedElements = inkCanvas.GetSelectedElements();

            var validElements = rawSelectedElements
                .OfType<FrameworkElement>()
                .Where(el => IsBitmapLikeCanvasElement(el))
                .ToList();

            // 如果套索圈中了墨迹或元素
            if ((selectedStrokes != null && selectedStrokes.Count > 0) || validElements.Count > 0)
            {
                _selectedElements.Clear();
                foreach (var el in validElements)
                {
                    _selectedElements.Add(el);
                }

                currentSelectedElement = (_selectedElements.Count == 1 && (selectedStrokes == null || selectedStrokes.Count == 0))
                    ? _selectedElements.First()
                    : null;

                ResetOrientedSelectionBox();
                BorderStrokeSelectionClone.Background = Brushes.Transparent;
                UpdateSelectionDisplay();
                SetGeometryConstructionSelectionInputMode(geometryDescriptor != null);
                return;
            }

            // 如果套索没圈中内容，但此时有之前点选的元素
            if (_selectedElements.Count > 0)
            {
                UpdateSelectionDisplay();
                return;
            }

            // 没有选中任何内容，隐藏选择框与工具栏
            ClearAllSelection();
        }


        /// <summary>
        /// 更新墨迹选中栏位置
        /// </summary>
        /// <remarks>
        /// 计算墨迹选中栏的位置，确保在墨迹下方显示
        /// 如果选中栏会超出屏幕底部，则显示在墨迹上方
        /// 如果上方也没有空间，则显示在顶部
        /// </remarks>
        private bool updateBorderStrokeSelectionControlLocation()
        {
            // Deferred GPU previews keep Stroke.StylusPoints at their pre-gesture positions
            // while the oriented selection box tracks the cached visual transform. Never union
            // that stale model bounds with the live box or the toolbar lands between the two.
            var bounds = _hasOrientedSelectionBox && _selectionBoxWidth > 0 && _selectionBoxHeight > 0
                ? GetOrientedSelectionScreenBounds()
                : GetCompositeSelectionBounds();
            if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
            {
                bounds = inkCanvas.GetSelectionBounds();
            }

            var borderLeft = (bounds.Left + bounds.Right - BorderStrokeSelectionControlWidth) / 2;
            var borderTop = bounds.Bottom + 10; // 在选区下方10像素处显示
            if (borderLeft < 0) borderLeft = 0;
            if (borderTop < 0) borderTop = 0;
            if (Width - borderLeft < BorderStrokeSelectionControlWidth || double.IsNaN(borderLeft))
                borderLeft = Width - BorderStrokeSelectionControlWidth;
            if (Height - borderTop < BorderStrokeSelectionControlHeight || double.IsNaN(borderTop))
                borderTop = Height - BorderStrokeSelectionControlHeight;

            // 确保选中栏始终显示在选区下方；如果超出屏幕底部，则显示在上方
            if (borderTop + BorderStrokeSelectionControlHeight > Height)
            {
                borderTop = bounds.Top - BorderStrokeSelectionControlHeight - 10;
                if (borderTop < 0) borderTop = 10;
            }

            BorderStrokeSelectionControl.Margin = new Thickness(borderLeft, borderTop, 0, 0);

            bool isFlyoutAbove = false;
            if (BorderStrokeSelectionPropertiesFlyout != null &&
                BorderStrokeSelectionPropertiesFlyout.Visibility == Visibility.Visible)
            {
                double flyoutWidth = BorderStrokeSelectionPropertiesFlyout.ActualWidth > 0
                    ? BorderStrokeSelectionPropertiesFlyout.ActualWidth
                    : BorderStrokeSelectionPropertiesFlyout.Width;
                double flyoutHeight = BorderStrokeSelectionPropertiesFlyout.ActualHeight > 0
                    ? BorderStrokeSelectionPropertiesFlyout.ActualHeight
                    : 260.0;

                double flyoutLeft = borderLeft;
                if (flyoutLeft + flyoutWidth > Width)
                    flyoutLeft = Math.Max(0, Width - flyoutWidth);

                double flyoutTop = borderTop + BorderStrokeSelectionControlHeight + 10;
                if (flyoutTop + flyoutHeight > Height)
                {
                    isFlyoutAbove = true;
                    flyoutTop = borderTop - flyoutHeight - 10;
                    if (flyoutTop < 0) flyoutTop = 10;
                }

                BorderStrokeSelectionPropertiesFlyout.Margin = new Thickness(flyoutLeft, flyoutTop, 0, 0);
            }

            return isFlyoutAbove;
        }
        /// <summary>
        /// 处理墨迹选择覆盖层操作开始事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">操作开始事件参数</param>
        /// <remarks>
        /// 设置操作模式为所有模式
        /// </remarks>
        private void GridInkCanvasSelectionCover_ManipulationStarting(object sender, ManipulationStartingEventArgs e)
        {
            e.Mode = ManipulationModes.All;
            CommitSelectionWheelGesture();
            if (!_selectionPreviewSessionActive && inkCanvas?.GetSelectedStrokes().Count > 0)
            {
                PrepareCompositeTransformBaseline();
                BeginCompositeSelectionPreview();
            }
        }

        /// <summary>
        /// 处理墨迹选择覆盖层操作完成事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">操作完成事件参数</param>
        /// <remarks>
        /// 如果有 StrokeManipulationHistory，则提交历史记录
        /// 如果有 DrawingAttributesHistory，则提交历史记录
        /// </remarks>
        private void GridInkCanvasSelectionCover_ManipulationCompleted(object sender, ManipulationCompletedEventArgs e)
        {
            CommitCompositeTransformHistory();

            if (DrawingAttributesHistory.Count > 0)
            {
                timeMachine.CommitStrokeDrawingAttributesHistory(DrawingAttributesHistory);
                DrawingAttributesHistory = new Dictionary<Stroke, Tuple<DrawingAttributes, DrawingAttributes>>();
                foreach (var item in DrawingAttributesHistoryFlag)
                {
                    item.Value.Clear();
                }
            }

            RefreshStrokeSelectionChrome();
        }

        /// <summary>
        /// 处理选择覆盖层的操作增量事件，将来自触摸或操作的平移、缩放和旋转应用到当前选中的墨迹上并更新选择控件位置。
        /// </summary>
        /// <param name="sender">触发事件的元素（通常为选择覆盖层）。</param>
        /// <param name="e">包含平移、缩放和旋转增量的 ManipulationDeltaEventArgs。</param>
        /// <remarks>
        /// - 当只有单指触摸且已有选中墨迹时，不在此处处理拖动（由 TouchMove 处理）。
        /// - 三指及以上触摸时禁用缩放。 
        /// - 若 StrokesSelectionClone 非空，则对其内的墨迹应用变换；否则在允许两指旋转时也会应用旋转变换。 
        /// - 处理完成后会刷新并更新边框/选择控件的位置。
        /// </remarks>
        private void GridInkCanvasSelectionCover_ManipulationDelta(object sender, ManipulationDeltaEventArgs e)
        {
            if (TryBlockFrozenPageMutation("移动或缩放墨迹"))
            {
                e.Handled = true;
                return;
            }
            try
            {
                if (dec.Count >= 1)
                {
                    // 单指时，让TouchMove处理拖动
                    if (dec.Count == 1 && inkCanvas.GetSelectedStrokes().Count > 0)
                    {
                        return;
                    }

                    bool disableScale = dec.Count >= 3;
                    var md = e.DeltaManipulation;
                    var trans = md.Translation; // 获得位移矢量
                    var rotate = md.Rotation; // 获得旋转角度
                    var scale = md.Scale; // 获得缩放倍数

                    var m = new Matrix();

                    // Find center of element and then transform to get current location of center
                    var fe = e.Source as FrameworkElement;
                    var center = new Point(fe.ActualWidth / 2, fe.ActualHeight / 2);
                    center = new Point(inkCanvas.GetSelectionBounds().Left + inkCanvas.GetSelectionBounds().Width / 2,
                        inkCanvas.GetSelectionBounds().Top + inkCanvas.GetSelectionBounds().Height / 2);
                    center = m.Transform(center); // 转换为矩阵缩放和旋转的中心点

                    // Update matrix to reflect translation/rotation
                    m.Translate(trans.X, trans.Y); // 移动
                    if (!disableScale)
                        m.ScaleAt(scale.X, scale.Y, center.X, center.Y); // 缩放

                    var strokes = inkCanvas.GetSelectedStrokes();
                    if (StrokesSelectionClone.Count != 0)
                        strokes = StrokesSelectionClone;
                    else if (Settings.Gesture.IsEnableTwoFingerRotationOnSelection)
                        m.RotateAt(rotate, center.X, center.Y); // 旋转

                    bool deferred = HasDeferredSelectionPreview;
                    if (deferred)
                    {
                        _pendingCompositeStrokeMatrix = Matrix.Multiply(_pendingCompositeStrokeMatrix, m);
                        UpdateDeferredSelectionPreview(_pendingCompositeStrokeMatrix);
                        if (_hasOrientedSelectionBox)
                        {
                            _selectionBoxCenter = m.Transform(_selectionBoxCenter);
                            if (!disableScale)
                            {
                                _selectionBoxWidth *= scale.X;
                                _selectionBoxHeight *= scale.Y;
                            }
                            if (Settings.Gesture.IsEnableTwoFingerRotationOnSelection)
                                _selectionBoxAngle = (_selectionBoxAngle + rotate) % 360.0;
                        }
                    }
                    else
                    {
                        // 应用变换到选中的墨迹（含笔尖宽度/矩形荧光笔同步缩放与旋转）
                        bool hasLinear = HasNonIdentityLinearTransform(m);
                        bool previousApplying = _isApplyingCanvasGesture;
                        _isApplyingCanvasGesture = true;
                        _gpuInkHost?.BeginBatchUpdate();
                        try
                        {
                            foreach (var stroke in strokes)
                            {
                                stroke.Transform(m, false);
                                if (hasLinear)
                                    TransformStrokeDrawingAttributes(stroke, m);
                            }
                        }
                        finally
                        {
                            _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                            _isApplyingCanvasGesture = previousApplying;
                        }
                    }

                    if (!deferred)
                        updateBorderStrokeSelectionControlLocation();
                    UpdateCompositeSelectionOverlay(rebuildHighlight: false);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"墨迹ManipulationDelta错误: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 处理选区覆盖层的触摸按下事件：记录触摸设备 ID，并在第一个触点时保存选择中心与用于拖拽的初始触点位置。
        /// </summary>
        /// <param name="sender">事件源（触摸事件的发送者）。</param>
        /// <param name="e">触摸事件参数，包含触点位置与设备 ID。</param>
        private void GridInkCanvasSelectionCover_TouchDown(object sender, TouchEventArgs e)
        {
            if (TryBlockFrozenPageMutation("移动墨迹"))
            {
                e.Handled = true;
                return;
            }
            dec.Add(e.TouchDevice.Id);
            //设备1个的时候，记录中心点
            if (dec.Count == 1)
            {
                var touchPoint = e.GetTouchPoint(null);
                centerPoint = touchPoint.Position;
                lastTouchPointOnGridInkCanvasCover = touchPoint.Position;

                var touchPointInCanvas = e.GetTouchPoint(inkCanvas);
                lastDragPointInCanvas = touchPointInCanvas.Position;
                if (inkCanvas.GetSelectedStrokes().Count > 0)
                {
                    CommitSelectionWheelGesture();
                    PrepareCompositeTransformBaseline();
                    BeginCompositeSelectionPreview();
                }
            }
        }

        /// <summary>
        /// 处理选区覆盖层的触摸结束事件：更新触摸跟踪状态并根据触摸位置和当前选区状态显示或隐藏选区覆盖层与克隆集合。
        /// </summary>
        /// <param name="sender">触发事件的对象（通常为选区覆盖层）。</param>
        /// <param name="e">触摸事件参数，包含触点信息。</param>
        private void GridInkCanvasSelectionCover_TouchUp(object sender, TouchEventArgs e)
        {
            dec.Remove(e.TouchDevice.Id);
            if (dec.Count >= 1) return;
            isProgramChangeStrokeSelection = false;

            lastDragPointInCanvas = new Point(0, 0);

            var touchUpPoint = e.GetTouchPoint(null).Position;
            if (lastTouchPointOnGridInkCanvasCover == touchUpPoint)
            {
                var touchPointInCanvas = e.GetTouchPoint(inkCanvas).Position;
                var selectionBounds = inkCanvas.GetSelectionBounds();

                if (selectionBounds.Contains(touchPointInCanvas))
                {
                    StrokesSelectionClone = new StrokeCollection();
                    CancelSelectionGesturePreview();
                    RefreshStrokeSelectionChrome();
                    return;
                }

                CancelSelectionGesturePreview();
                isProgramChangeStrokeSelection = true;
                inkCanvas.Select(new StrokeCollection());
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
                isProgramChangeStrokeSelection = false;
                StrokesSelectionClone = new StrokeCollection();
                HideSelectionDisplay();
            }
            else if (inkCanvas.GetSelectedStrokes().Count == 0)
            {
                CancelSelectionGesturePreview();
                GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
                StrokesSelectionClone = new StrokeCollection();
                HideSelectionDisplay();
            }
            else
            {
                StrokesSelectionClone = new StrokeCollection();
                CommitCompositeTransformHistory();
                RefreshStrokeSelectionChrome();
            }
        }

        /// <summary>
        /// 处理触摸移动事件，按单指拖动并平移当前选中的墨迹，同时更新选择控件的位置。
        /// </summary>
        /// <remarks>仅在存在选中墨迹且当前仅有一个触摸点时生效；若起始触摸点未记录（lastDragPointInCanvas 为 (0,0)）则不移动。只有当触摸位移在任一方向超过 1 像素时，才对每条选中墨迹应用平移变换，并更新选择控件位置与最后触摸点。</remarks>
        private void GridInkCanvasSelectionCover_TouchMove(object sender, TouchEventArgs e)
        {
            if (TryBlockFrozenPageMutation("移动墨迹"))
            {
                e.Handled = true;
                return;
            }
            // 处理触摸移动事件 - 用于拖动选中的墨迹
            if (inkCanvas.GetSelectedStrokes().Count > 0 && dec.Count == 1)
            {
                var currentTouchPoint = e.GetTouchPoint(inkCanvas).Position;

                // 检查是否有有效的起始触摸点
                if (lastDragPointInCanvas != new Point(0, 0))
                {
                    var delta = currentTouchPoint - lastDragPointInCanvas;

                    // 只有当移动距离足够大时才进行拖动（避免微小移动造成的抖动）
                    if (Math.Abs(delta.X) > 1 || Math.Abs(delta.Y) > 1)
                    {
                        MoveCompositeSelection(delta);

                        // 更新最后触摸点
                        lastDragPointInCanvas = currentTouchPoint;
                    }
                }
            }
        }

        private Point lastTouchPointOnGridInkCanvasCover = new Point(0, 0);
        private Point lastDragPointInCanvas = new Point(0, 0);

        /// <summary>
        /// 切换到选择（套索）工具模式并同步光标显示。
        /// </summary>
        /// <remarks>
        /// 同时取消强制橡皮擦和点式橡皮擦状态，并将绘制形状模式重置为默认（0）。
        /// </remarks>
        private void LassoSelect_Click(object sender, RoutedEventArgs e)
        {
            if (TryEnterPresentationElementSelection()) return;
            forceEraser = false;
            forcePointEraser = false;
            drawingShapeMode = 0;
            // 使用集中化的工具模式切换方法
            SetCurrentToolMode(InkCanvasEditingMode.Select);
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        /// <summary>
        /// 处理套索选择按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 设置工具模式为选择模式
        /// 启用墨迹画布的操作支持
        /// 设置光标为选择模式光标
        /// </remarks>
        private void BtnLassoSelect_Click(object sender, RoutedEventArgs e)
        {
            if (TryEnterPresentationElementSelection()) return;
            forceEraser = false;
            forcePointEraser = false;
            drawingShapeMode = 0;
            // 使用集中化的工具模式切换方法
            SetCurrentToolMode(InkCanvasEditingMode.Select);
            inkCanvas.IsManipulationEnabled = false;
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        #region UIElement Selection and Resize

        /// <summary>
        /// 获取UI元素的边界
        /// </summary>
        /// <param name="element">UI元素</param>
        /// <returns>UI元素的边界矩形</returns>
        /// <remarks>
        /// 如果元素是FrameworkElement，获取其位置和大小
        /// 如果元素有RenderTransform，尝试使用变换后的边界
        /// 如果变换失败，回退到简单计算
        /// 如果元素不是FrameworkElement，返回空矩形
        /// </remarks>
        private Rect GetUIElementBounds(UIElement element)
        {
            if (element is FrameworkElement fe)
            {
                var left = InkCanvas.GetLeft(element);
                var top = InkCanvas.GetTop(element);

                if (double.IsNaN(left)) left = 0;
                if (double.IsNaN(top)) top = 0;

                var width = fe.ActualWidth > 0 ? fe.ActualWidth : fe.Width;
                var height = fe.ActualHeight > 0 ? fe.ActualHeight : fe.Height;

                // 检查是否有RenderTransform
                if (fe.RenderTransform != null && fe.RenderTransform != Transform.Identity)
                {
                    try
                    {
                        // 如果有变换，使用变换后的边界
                        var transform = element.TransformToAncestor(inkCanvas);
                        var elementBounds = new Rect(0, 0, width, height);
                        var transformedBounds = transform.TransformBounds(elementBounds);
                        return transformedBounds;
                    }
                    catch
                    {
                        // 变换失败时回退到简单计算
                        return new Rect(left, top, width, height);
                    }
                }

                // 没有变换时直接使用位置和大小
                return new Rect(left, top, width, height);
            }

            return new Rect(0, 0, 0, 0);
        }

        #endregion

        #region Selection Display and Resize Handles
        /// <summary>
        /// 当前复合选区中包含的所有非墨迹媒体元素（图片、视频、PDF等）
        /// </summary>
        public readonly HashSet<FrameworkElement> _selectedElements = new();

        public class ElementTransformSnapshot
        {
            public double BaseLeft { get; set; }
            public double BaseTop { get; set; }
            public double ScaleX { get; set; }
            public double ScaleY { get; set; }
            public double TranslateX { get; set; }
            public double TranslateY { get; set; }
            public double RotateAngle { get; set; }
            public Point VisualCenterCanvas { get; set; }
            public Size VisualSize { get; set; }
        }

        private readonly Dictionary<FrameworkElement, ElementTransformSnapshot> _elementInitialStates = new();
        private Rect _compositeTransformInitialBounds;
        private Vector _accumulatedCompositeResizeDelta;
        private Vector _accumulatedCompositeMoveDelta;
        private double _accumulatedCompositeRotateAngle;
        private ImageResizeCorner? _activeCompositeResizeCorner;
        private bool _hasOrientedSelectionBox;
        private Point _selectionBoxCenter;
        private double _selectionBoxWidth;
        private double _selectionBoxHeight;
        private double _selectionBoxAngle;
        private Point _initialSelectionBoxCenter;
        private double _initialSelectionBoxWidth;
        private double _initialSelectionBoxHeight;
        private double _initialSelectionBoxAngle;

        private void ResetOrientedSelectionBox()
        {
            _hasOrientedSelectionBox = false;
            _selectionBoxCenter = default;
            _selectionBoxWidth = 0;
            _selectionBoxHeight = 0;
            _selectionBoxAngle = 0;
        }

        private void RefreshSelectionChromeAfterHistoryReplay()
        {
            if (inkCanvas == null) return;
            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            if ((selectedStrokes == null || selectedStrokes.Count == 0)
                && (_selectedElements == null || _selectedElements.Count == 0))
                return;

            CancelSelectionGesturePreview();
            if (_strokeTransformInitialPoints != null
                && _strokeTransformInitialAttributes != null
                && _elementInitialStates != null)
                ResetCompositeTransformBaseline();
            ResetOrientedSelectionBox();
            UpdateSelectedInkHighlight();
            UpdateCompositeSelectionOverlay(rebuildHighlight: false);
            _selectedInkHighlightBaselineMatrix = _selectedInkHighlightMatrix;
        }

        private void EnsureOrientedSelectionBox(Rect fallbackBounds)
        {
            if (_hasOrientedSelectionBox && _selectionBoxWidth > 0 && _selectionBoxHeight > 0)
                return;
            if (fallbackBounds.IsEmpty || fallbackBounds.Width <= 0 || fallbackBounds.Height <= 0)
                return;
            _selectionBoxCenter = new Point(
                fallbackBounds.Left + fallbackBounds.Width * 0.5,
                fallbackBounds.Top + fallbackBounds.Height * 0.5);
            _selectionBoxWidth = fallbackBounds.Width;
            _selectionBoxHeight = fallbackBounds.Height;
            _selectionBoxAngle = 0;
            _hasOrientedSelectionBox = true;
        }

        private Rect GetOrientedSelectionScreenBounds()
        {
            if (!_hasOrientedSelectionBox || _selectionBoxWidth <= 0 || _selectionBoxHeight <= 0)
                return Rect.Empty;
            double rad = _selectionBoxAngle * Math.PI / 180.0;
            double cos = Math.Abs(Math.Cos(rad));
            double sin = Math.Abs(Math.Sin(rad));
            double halfW = (cos * _selectionBoxWidth + sin * _selectionBoxHeight) * 0.5;
            double halfH = (sin * _selectionBoxWidth + cos * _selectionBoxHeight) * 0.5;
            return new Rect(_selectionBoxCenter.X - halfW, _selectionBoxCenter.Y - halfH, halfW * 2.0, halfH * 2.0);
        }

        private void GridInkCanvasSelectionCover_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (GridInkCanvasSelectionCover.IsVisible && inkCanvas.GetSelectedStrokes().Count > 0)
            {
                updateBorderStrokeSelectionControlLocation();
                UpdateSelectionDisplay();
            }
            else if (currentSelectedElement == null)
            {
                HideSelectionDisplay();
            }
        }

        private void RefreshStrokeSelectionChrome()
        {
            if (inkCanvas.GetSelectedStrokes().Count == 0)
            {
                HideSelectionDisplay();
                return;
            }

            GridInkCanvasSelectionCover.Visibility = Visibility.Visible;
            updateBorderStrokeSelectionControlLocation();
            UpdateCompositeSelectionOverlay(
                rebuildHighlight: _selectedInkHighlightVisual == null
                    || SelectedInkHighlightLayer?.Visibility != Visibility.Visible);
        }

        /// <summary>
        /// 计算当前复合选区（选中的墨迹 + 选中的所有媒体元素）的联合正外接矩形
        /// </summary>
        public Rect GetCompositeSelectionBounds()
        {
            Rect unionBounds = Rect.Empty;

            var strokes = inkCanvas?.GetSelectedStrokes();
            if (strokes != null && strokes.Count > 0)
            {
                var strokeBounds = inkCanvas.GetSelectionBounds();
                if (!strokeBounds.IsEmpty && strokeBounds.Width > 0 && strokeBounds.Height > 0)
                {
                    unionBounds = strokeBounds;
                }
            }

            foreach (var elem in _selectedElements)
            {
                if (elem == null || elem.Visibility != Visibility.Visible) continue;
                var b = GetUIElementBounds(elem);
                if (!b.IsEmpty && b.Width > 0 && b.Height > 0)
                {
                    unionBounds = unionBounds.IsEmpty ? b : Rect.Union(unionBounds, b);
                }
            }

            return unionBounds;
        }

        /// <summary>
        /// 在画布上显示当前复合选区的统一选择框与工具栏（与图片/墨迹共用 ImageSelectionOverlay）。
        /// </summary>
        private void UpdateSelectionDisplay()
        {
            UpdateCompositeSelectionOverlay();
        }

        /// <summary>
        /// 隐藏选区选择框与工具栏。
        /// </summary>
        private void HideSelectionDisplay()
        {
            HideStrokeSelectionOverlay();
            HideImageResizeHandles();
        }

        private void UpdateStrokeSelectionOverlay()
        {
            UpdateCompositeSelectionOverlay();
        }

        public void UpdateCompositeSelectionOverlay(bool rebuildHighlight = true)
        {
            try
            {
                if (inkCanvas == null || ImageSelectionOverlay == null) return;

                var bounds = GetCompositeSelectionBounds();
                if (bounds.IsEmpty || bounds.Width <= 0 || bounds.Height <= 0)
                {
                    HideSelectionDisplay();
                    return;
                }

                EnsureImageOverlayHooks();

                var strokes = inkCanvas.GetSelectedStrokes();
                bool hasStrokes = strokes != null && strokes.Count > 0;

                // 仅选中单张元素且无墨迹时：跟随该元素局部旋转与专属图片工具栏
                if (_selectedElements.Count == 1 && !hasStrokes)
                {
                    ResetOrientedSelectionBox();
                    ClearSelectedInkHighlight();
                    var singleElem = _selectedElements.First();
                    currentSelectedElement = singleElem;
                    AttachOverlayTracking(singleElem);
                    UpdateImageResizeHandlesPosition(default);
                    UpdateSelectionOverlayHandleVisibility();
                    ImageSelectionOverlay.Visibility = Visibility.Visible;

                    if (BorderImageSelectionControl != null)
                    {
                        BorderImageSelectionControl.Visibility = Visibility.Visible;
                        UpdateImageSelectionToolbarPosition(singleElem);
                    }
                    if (BorderStrokeSelectionControl != null)
                    {
                        BorderStrokeSelectionControl.Visibility = Visibility.Collapsed;
                    }
                    HideStrokeSelectionPropertiesFlyout();

                    SuppressNativeInkCanvasSelectionAdorners();
                    return;
                }

                // 复合选区（墨迹+图片、或多图片、或纯墨迹）
                if (rebuildHighlight || _selectedInkHighlightVisual == null || SelectedInkHighlightLayer?.Visibility != Visibility.Visible)
                {
                    UpdateSelectedInkHighlight();
                }
                DetachOverlayTracking();
                EnsureOrientedSelectionBox(bounds);
                ImageSelectionOverlay.SetMode(SelectionOverlayMode.Element);
                ImageSelectionOverlay.UpdateFrame(_selectionBoxCenter, _selectionBoxWidth, _selectionBoxHeight, _selectionBoxAngle);
                UpdateSelectionOverlayHandleVisibility();
                ImageSelectionOverlay.Visibility = Visibility.Visible;

                if (BorderStrokeSelectionControl != null)
                {
                    BorderStrokeSelectionControl.Visibility = Visibility.Visible;
                    updateBorderStrokeSelectionControlLocation();
                    if (BorderStrokeSelectionPropertiesFlyout?.Visibility == Visibility.Visible)
                    {
                        SyncStrokeSelectionPropertiesUI();
                    }
                }
                if (BorderImageSelectionControl != null)
                {
                    BorderImageSelectionControl.Visibility = Visibility.Collapsed;
                }

                SuppressNativeInkCanvasSelectionAdorners();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"更新复合选区失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private void HideStrokeSelectionOverlay()
        {
            try
            {
                if (BorderStrokeSelectionControl != null)
                {
                    BorderStrokeSelectionControl.Visibility = Visibility.Collapsed;
                }
                HideStrokeSelectionPropertiesFlyout();
                if (_selectedElements.Count == 0 && currentSelectedElement == null && ImageSelectionOverlay != null)
                {
                    ImageSelectionOverlay.Visibility = Visibility.Collapsed;
                }
                if (GridInkCanvasSelectionCover != null)
                {
                    GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
                }
                ResetOrientedSelectionBox();
                ClearSelectedInkHighlight();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"隐藏墨迹选中框失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 全局清除所有选择状态（包括墨迹和图片），并关闭所有选择框与工具栏
        /// </summary>
        public void ClearAllSelection()
        {
            try
            {
                CommitSelectionWheelGesture();

                // 1. 清除图片/元素选择
                if (_selectedElements.Count > 0 || currentSelectedElement != null)
                {
                    var elements = _selectedElements.ToList();
                    _selectedElements.Clear();
                    currentSelectedElement = null;
                    foreach (var elem in elements)
                    {
                        try { UnselectElement(elem); } catch { }
                    }
                }

                // 2. 清除墨迹选择
                if (inkCanvas != null && inkCanvas.GetSelectedStrokes().Count > 0)
                {
                    var previousEditingMode = inkCanvas.EditingMode;
                    isProgramChangeStrokeSelection = true;
                    try
                    {
                        inkCanvas.Select(new StrokeCollection());
                    }
                    finally
                    {
                        isProgramChangeStrokeSelection = false;
                        if (inkCanvas.EditingMode != previousEditingMode)
                            inkCanvas.EditingMode = previousEditingMode;
                    }
                }

                // 3. 隐藏新旧选择框、参数化几何控制点与浮动栏
                ClearGeometryConstructionHandleOverlay();
                HideSelectionDisplay();
                HideImageResizeHandles();

                if (BorderStrokeSelectionControl != null)
                    BorderStrokeSelectionControl.Visibility = Visibility.Collapsed;
                HideStrokeSelectionPropertiesFlyout();

                if (BorderImageSelectionControl != null)
                    BorderImageSelectionControl.Visibility = Visibility.Collapsed;

                if (ImageSelectionOverlay != null)
                    ImageSelectionOverlay.Visibility = Visibility.Collapsed;

                if (GridInkCanvasSelectionCover != null)
                    GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;

                // 4. 重置缓存
                CancelSelectionGesturePreview();
                ResetOrientedSelectionBox();
                ClearSelectedInkHighlight();
                StrokesSelectionClone?.Clear();
                _strokeTransformInitialPoints?.Clear();
                _strokeTransformInitialAttributes?.Clear();
                _strokeTransformInitialGeometries?.Clear();
                ResetCompositeTransformBaseline();

                // 5. 再次抑制原生选择修饰器
                SuppressNativeInkCanvasSelectionAdorners();

                // 鼠标工具下选择框刚被收起时，光标感知穿透缓存仍保留着旧选择栏矩形。
                // 若此时物理光标恰好停在旧工具栏位置，主窗口会保持非穿透，触屏点桌面也会被吞掉。
                if (currentMode == 0 && !_isVideoPresenterSpecialMode
                    && !IsExternalAnnotationActive && !_presentationElementSelection
                    && string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase))
                {
                    InvalidateChromeHitTestCache();
                    ApplyCursorInputRouting();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Selection] ClearAllSelection 异常: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// Starts a GPU-composited selection gesture when a render host is available.
        /// The stroke points stay untouched until the gesture ends; every frame only updates
        /// the transform of the cached selected-ink bitmap.
        /// </summary>
        private void BeginCompositeSelectionPreview()
        {
            _pendingCompositeStrokeMatrix = Matrix.Identity;
            _pendingCompositeStrokeScaleX = 1;
            _pendingCompositeStrokeScaleY = 1;
            _pendingCompositeStrokeTipRotation = 0;
            var selected = inkCanvas?.GetSelectedStrokes();
            _selectionPreviewSessionActive = selected != null && selected.Count > 0
                && _gpuInkHost?.BeginSelectionPreview(selected) == true;
        }

        private bool HasDeferredSelectionPreview =>
            _selectionPreviewSessionActive && _gpuInkHost?.IsSelectionPreviewActive == true;

        private void CancelSelectionGesturePreview()
        {
            if (!_selectionPreviewSessionActive) return;
            _gpuInkHost?.CancelSelectionPreviewGesture();
            _selectionPreviewSessionActive = false;
            _pendingCompositeStrokeMatrix = Matrix.Identity;
            _pendingCompositeStrokeScaleX = 1;
            _pendingCompositeStrokeScaleY = 1;
            _pendingCompositeStrokeTipRotation = 0;
        }

        private bool CommitDeferredSelectionPreview()
        {
            if (!_selectionPreviewSessionActive) return false;
            var strokes = inkCanvas?.GetSelectedStrokes();
            var matrix = _pendingCompositeStrokeMatrix;
            double scaleX = _pendingCompositeStrokeScaleX;
            double scaleY = _pendingCompositeStrokeScaleY;
            double tipRotation = _pendingCompositeStrokeTipRotation;
            bool changed = !matrix.IsIdentity
                || Math.Abs(scaleX - 1) > 1e-6 || Math.Abs(scaleY - 1) > 1e-6
                || Math.Abs(tipRotation) > 1e-4;

            bool committed = false;
            if (!changed)
            {
                _gpuInkHost?.CancelSelectionPreviewGesture();
            }
            else
            {
                void Apply()
                {
                    if (strokes == null) return;
                    bool hasLinear = HasNonIdentityLinearTransform(matrix);
                    foreach (var stroke in strokes)
                    {
                        if (!matrix.IsIdentity)
                            stroke.Transform(matrix, false);
                        if (hasLinear)
                        {
                            TransformStrokeDrawingAttributes(stroke, matrix);
                        }
                        else
                        {
                            if (Math.Abs(scaleX - 1) > 1e-6 || Math.Abs(scaleY - 1) > 1e-6)
                                ScaleStrokeDrawingAttributes(stroke, scaleX, scaleY);
                            if (Math.Abs(tipRotation) > 1e-4)
                                RotateStrokeTipIfNeeded(stroke, tipRotation);
                        }
                    }
                }

                var previousApplying = _isApplyingCanvasGesture;
                _isApplyingCanvasGesture = true;
                try
                {
                    committed = _gpuInkHost?.CommitSelectionPreview(Apply) == true;
                    if (!committed) Apply();
                }
                finally
                {
                    _isApplyingCanvasGesture = previousApplying;
                }
                if (committed && strokes != null && strokes.Count > 0)
                    UpdateGestureCircleGeometry(strokes);
            }

            _selectionPreviewSessionActive = false;
            _pendingCompositeStrokeMatrix = Matrix.Identity;
            _pendingCompositeStrokeScaleX = 1;
            _pendingCompositeStrokeScaleY = 1;
            _pendingCompositeStrokeTipRotation = 0;
            return committed;
        }

        private void UpdateDeferredSelectionPreview(Matrix pendingDelta)
        {
            if (!HasDeferredSelectionPreview) return;
            _gpuInkHost.UpdateSelectionPreview(pendingDelta);
        }

        /// <summary>
        /// 为复合选区（选中的墨迹与所有选中元素）建立交互变换基准快照。
        /// </summary>
        private Dictionary<FilledGlyphStroke, Geometry> _strokeTransformInitialGeometries;
        private Dictionary<FilledGlyphStroke, Geometry> StrokeTransformInitialGeometries =>
            _strokeTransformInitialGeometries ??= new Dictionary<FilledGlyphStroke, Geometry>();

        public void PrepareCompositeTransformBaseline()
        {
            if (inkCanvas == null) return;

            // 1. 墨迹快照
            _strokeTransformInitialPoints.Clear();
            _strokeTransformInitialAttributes.Clear();
            StrokeTransformInitialGeometries.Clear();
            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            if (selectedStrokes != null)
            {
                foreach (var stroke in selectedStrokes)
                {
                    _strokeTransformInitialPoints[stroke] = stroke.StylusPoints.Clone();
                    _strokeTransformInitialAttributes[stroke] = stroke.DrawingAttributes.Clone();
                    if (stroke is FilledGlyphStroke glyph && glyph.GlyphGeometry != null)
                        StrokeTransformInitialGeometries[glyph] = glyph.GlyphGeometry;
                }
            }

            // 2. 元素快照
            _elementInitialStates.Clear();
            foreach (var elem in _selectedElements)
            {
                if (elem == null) continue;
                var (ox, oy, visW, visH) = GetElementVisualBox(elem);
                double left = InkCanvas.GetLeft(elem); if (double.IsNaN(left)) left = 0;
                double top = InkCanvas.GetTop(elem); if (double.IsNaN(top)) top = 0;

                double sx = 1, sy = 1, tx = 0, ty = 0, angle = 0;
                if (elem.RenderTransform is TransformGroup tg)
                {
                    var st = tg.Children.OfType<ScaleTransform>().FirstOrDefault();
                    var tt = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
                    var rt = tg.Children.OfType<RotateTransform>().FirstOrDefault();
                    if (st != null) { sx = st.ScaleX; sy = st.ScaleY; }
                    if (tt != null) { tx = tt.X; ty = tt.Y; }
                    if (rt != null) { angle = rt.Angle; }
                }

                Point visualCenterLocal = new Point(ox + visW / 2, oy + visH / 2);
                Point centerCanvas;
                try
                {
                    centerCanvas = elem.TransformToAncestor(inkCanvas).Transform(visualCenterLocal);
                }
                catch
                {
                    centerCanvas = new Point(left + tx + (ox + visW / 2) * sx, top + ty + (oy + visH / 2) * sy);
                }

                _elementInitialStates[elem] = new ElementTransformSnapshot
                {
                    BaseLeft = left,
                    BaseTop = top,
                    ScaleX = sx,
                    ScaleY = sy,
                    TranslateX = tx,
                    TranslateY = ty,
                    RotateAngle = angle,
                    VisualCenterCanvas = centerCanvas,
                    VisualSize = new Size(visW, visH)
                };
            }

            // 3. 初始外接包围盒 & OBB 快照
            _compositeTransformInitialBounds = GetCompositeSelectionBounds();
            EnsureOrientedSelectionBox(_compositeTransformInitialBounds);
            _initialSelectionBoxCenter = _selectionBoxCenter;
            _initialSelectionBoxWidth = _selectionBoxWidth;
            _initialSelectionBoxHeight = _selectionBoxHeight;
            _initialSelectionBoxAngle = _selectionBoxAngle;
            _accumulatedCompositeResizeDelta = new Vector(0, 0);
            _accumulatedCompositeMoveDelta = new Vector(0, 0);
            _accumulatedCompositeRotateAngle = 0;
            _activeCompositeResizeCorner = null;
            _selectedInkHighlightBaselineMatrix = _selectedInkHighlightMatrix;
        }

        public void ResetCompositeTransformBaseline()
        {
            _strokeTransformInitialPoints.Clear();
            _strokeTransformInitialAttributes.Clear();
            _strokeTransformInitialGeometries?.Clear();
            _elementInitialStates.Clear();
            _compositeTransformInitialBounds = Rect.Empty;
            _accumulatedCompositeResizeDelta = new Vector(0, 0);
            _accumulatedCompositeMoveDelta = new Vector(0, 0);
            _accumulatedCompositeRotateAngle = 0;
            _activeCompositeResizeCorner = null;
            _initialSelectionBoxCenter = default;
            _initialSelectionBoxWidth = 0;
            _initialSelectionBoxHeight = 0;
            _initialSelectionBoxAngle = 0;
            _selectedInkHighlightBaselineMatrix = _selectedInkHighlightMatrix;
        }

        private DrawingVisual _selectedInkHighlightVisual;
        private Matrix _selectedInkHighlightMatrix = Matrix.Identity;
        private Matrix _selectedInkHighlightBaselineMatrix = Matrix.Identity;
        private bool _rectangleSelectionActive;
        private bool _rectangleSelectionMouseActive;
        private int _rectangleSelectionTouchId = -1;
        private int _rectangleSelectionStylusId = -1;
        private Point _rectangleSelectionStartPoint;
        private Point _rectangleSelectionCurrentPoint;
        private bool _selectionOptionsPopupEventsAttached;
        private bool _isSyncingSelectionOptionsToggles;
        private readonly List<KeyValuePair<int, Point>> _selectionCanvasTouchContacts = new();
        private readonly Dictionary<int, TouchDevice> _selectionCanvasTouchDevices = new();
        private bool _isSelectionTwoFingerGestureActive;
        private bool _selectionCanvasEventsAttached;

        private void ApplySelectedInkHighlightStepMatrix(Matrix step)
        {
            if (_selectedInkHighlightVisual == null || step.IsIdentity) return;
            _selectedInkHighlightMatrix = Matrix.Multiply(_selectedInkHighlightMatrix, step);
            _selectedInkHighlightVisual.Transform = new MatrixTransform(_selectedInkHighlightMatrix);
        }

        private void ApplySelectedInkHighlightFromBaseline(Matrix baselineDelta)
        {
            if (_selectedInkHighlightVisual == null) return;
            _selectedInkHighlightMatrix = Matrix.Multiply(_selectedInkHighlightBaselineMatrix, baselineDelta);
            _selectedInkHighlightVisual.Transform = new MatrixTransform(_selectedInkHighlightMatrix);
        }

        private void UpdateSelectedInkHighlight()
        {
            if (SelectedInkHighlightLayer == null || inkCanvas == null) return;
            if (_gpuInkHost?.IsActive == true)
            {
                // GPU 墨迹层已经负责选中笔画的真实呈现；WPF 再按笔画重画一层
                // 高光会在每次选择变化时触发整页软件光栅化。
                ClearSelectedInkHighlight();
                return;
            }
            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            if (selectedStrokes == null || selectedStrokes.Count == 0)
            {
                ClearSelectedInkHighlight();
                return;
            }

            if (_selectedInkHighlightVisual == null)
            {
                _selectedInkHighlightVisual = new DrawingVisual();
                SelectedInkHighlightLayer.AddVisual(_selectedInkHighlightVisual);
            }

            _selectedInkHighlightMatrix = Matrix.Identity;
            _selectedInkHighlightVisual.Transform = Transform.Identity;

            var highlightColor = Color.FromArgb(64, 59, 130, 246);

            using (var dc = _selectedInkHighlightVisual.RenderOpen())
            {
                foreach (var stroke in selectedStrokes)
                {
                    var da = stroke.DrawingAttributes;
                    if (da == null) continue;

                    var haloDa = da.Clone();
                    haloDa.IsHighlighter = false;
                    haloDa.Color = highlightColor;
                    haloDa.Width = Math.Clamp(da.Width + 2.0, DrawingAttributes.MinWidth, DrawingAttributes.MaxWidth);
                    haloDa.Height = Math.Clamp(da.Height + 2.0, DrawingAttributes.MinHeight, DrawingAttributes.MaxHeight);
                    stroke.Draw(dc, haloDa);
                }
            }

            SelectedInkHighlightLayer.Visibility = Visibility.Visible;
        }

        private void ClearSelectedInkHighlight()
        {
            _selectedInkHighlightMatrix = Matrix.Identity;
            _selectedInkHighlightBaselineMatrix = Matrix.Identity;
            if (_selectedInkHighlightVisual != null)
            {
                _selectedInkHighlightVisual.Transform = Transform.Identity;
                using (_selectedInkHighlightVisual.RenderOpen()) { }
            }
            if (SelectedInkHighlightLayer != null)
            {
                SelectedInkHighlightLayer.Visibility = Visibility.Collapsed;
            }
        }

        private bool CanUseRectangleSelectionInput()
            => Settings?.Gesture?.UseRectangleSelection == true
               && !IsBoardRoamingMode
               && inkCanvas?.EditingMode == InkCanvasEditingMode.Select
               && RectangleSelectionInputLayer != null
               && RectangleSelectionMarquee != null;

        private void UpdateRectangleSelectionInputLayerState()
        {
            if (RectangleSelectionInputLayer == null) return;
            bool active = CanUseRectangleSelectionInput();
            if (!active && _rectangleSelectionActive)
                EndRectangleSelection(commit: false);
            RectangleSelectionInputLayer.Visibility =
                active ? Visibility.Visible : Visibility.Collapsed;
            RectangleSelectionInputLayer.IsHitTestVisible = active;
            RectangleSelectionInputLayer.Cursor = active ? Cursors.Cross : Cursors.Arrow;
            if (!active && RectangleSelectionMarquee != null)
                RectangleSelectionMarquee.Visibility = Visibility.Collapsed;
        }

        private Point RectangleSelectionPointToCanvas(Point layerPoint)
        {
            if (inkCanvas == null || RectangleSelectionInputLayer == null)
                return layerPoint;
            try
            {
                Point screenPoint = RectangleSelectionInputLayer.PointToScreen(layerPoint);
                return inkCanvas.PointFromScreen(screenPoint);
            }
            catch
            {
                return layerPoint;
            }
        }

        private bool BeginRectangleSelection(Point canvasPoint)
        {
            if (!CanUseRectangleSelectionInput()
                || !double.IsFinite(canvasPoint.X)
                || !double.IsFinite(canvasPoint.Y))
                return false;

            ClearAllSelection();
            _rectangleSelectionActive = true;
            _rectangleSelectionStartPoint = canvasPoint;
            _rectangleSelectionCurrentPoint = canvasPoint;
            UpdateRectangleSelectionMarquee();
            return true;
        }

        private void UpdateRectangleSelection(Point canvasPoint)
        {
            if (!_rectangleSelectionActive
                || !double.IsFinite(canvasPoint.X)
                || !double.IsFinite(canvasPoint.Y))
                return;
            _rectangleSelectionCurrentPoint = canvasPoint;
            UpdateRectangleSelectionMarquee();
        }

        private Rect GetRectangleSelectionRect()
        {
            double left = Math.Min(
                _rectangleSelectionStartPoint.X, _rectangleSelectionCurrentPoint.X);
            double top = Math.Min(
                _rectangleSelectionStartPoint.Y, _rectangleSelectionCurrentPoint.Y);
            double right = Math.Max(
                _rectangleSelectionStartPoint.X, _rectangleSelectionCurrentPoint.X);
            double bottom = Math.Max(
                _rectangleSelectionStartPoint.Y, _rectangleSelectionCurrentPoint.Y);
            return new Rect(left, top, Math.Max(0, right - left), Math.Max(0, bottom - top));
        }

        private void UpdateRectangleSelectionMarquee()
        {
            if (RectangleSelectionMarquee == null) return;
            Rect rect = GetRectangleSelectionRect();
            if (rect.Width < 1 || rect.Height < 1)
            {
                RectangleSelectionMarquee.Visibility = Visibility.Collapsed;
                return;
            }
            System.Windows.Controls.Canvas.SetLeft(
                RectangleSelectionMarquee, rect.Left);
            System.Windows.Controls.Canvas.SetTop(
                RectangleSelectionMarquee, rect.Top);
            RectangleSelectionMarquee.Width = rect.Width;
            RectangleSelectionMarquee.Height = rect.Height;
            RectangleSelectionMarquee.Visibility = Visibility.Visible;
        }

        private void EndRectangleSelection(bool commit)
        {
            if (!_rectangleSelectionActive)
                return;
            Rect selectionRect = GetRectangleSelectionRect();
            _rectangleSelectionActive = false;
            _rectangleSelectionMouseActive = false;
            _rectangleSelectionTouchId = -1;
            _rectangleSelectionStylusId = -1;
            if (RectangleSelectionMarquee != null)
                RectangleSelectionMarquee.Visibility = Visibility.Collapsed;
            try { RectangleSelectionInputLayer?.ReleaseMouseCapture(); } catch { }
            try { RectangleSelectionInputLayer?.ReleaseAllTouchCaptures(); } catch { }
            try { RectangleSelectionInputLayer?.ReleaseStylusCapture(); } catch { }
            if (commit && selectionRect.Width >= 4 && selectionRect.Height >= 4)
                CompleteRectangleSelection(selectionRect);
        }

        private void CompleteRectangleSelection(Rect selectionRect)
        {
            if (inkCanvas == null || selectionRect.IsEmpty
                || selectionRect.Width <= 0 || selectionRect.Height <= 0)
                return;

            var selectedStrokes = new StrokeCollection();
            foreach (Stroke stroke in inkCanvas.Strokes)
            {
                Rect bounds = GetRectangleSelectionStrokeBounds(stroke);
                if (!bounds.IsEmpty && selectionRect.IntersectsWith(bounds))
                    selectedStrokes.Add(stroke);
            }

            var selectedElements = new List<FrameworkElement>();
            foreach (UIElement child in inkCanvas.Children)
            {
                if (child is not FrameworkElement element
                    || element.Visibility != Visibility.Visible)
                    continue;
                if (!IsBitmapLikeCanvasElement(element)
                    && !IsSecAgentEditableSceneElement(element)
                    && !IsSecAgentEditableSceneGroup(element))
                    continue;
                Rect bounds = IsSecAgentEditableSceneElement(element)
                    || IsSecAgentEditableSceneGroup(element)
                    ? GetSceneElementBounds(element)
                    : GetUIElementBounds(element);
                if (!bounds.IsEmpty && selectionRect.IntersectsWith(bounds))
                    selectedElements.Add(element);
            }

            InkCanvasEditingMode previousMode = inkCanvas.EditingMode;
            isProgramChangeStrokeSelection = true;
            try
            {
                inkCanvas.Select(selectedStrokes);
            }
            finally
            {
                isProgramChangeStrokeSelection = false;
                if (inkCanvas.EditingMode != previousMode)
                    inkCanvas.EditingMode = previousMode;
            }

            _selectedElements.Clear();
            foreach (FrameworkElement element in selectedElements)
                _selectedElements.Add(element);
            currentSelectedElement = selectedStrokes.Count == 0
                && _selectedElements.Count == 1
                ? _selectedElements.First()
                : null;

            if (selectedStrokes.Count == 0 && _selectedElements.Count == 0)
            {
                ClearAllSelection();
                return;
            }

            ResetOrientedSelectionBox();
            UpdateSelectedInkHighlight();
            UpdateCompositeSelectionOverlay();
        }

        private static Rect GetRectangleSelectionStrokeBounds(Stroke stroke)
        {
            if (stroke?.StylusPoints == null || stroke.StylusPoints.Count == 0)
                return Rect.Empty;
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            foreach (StylusPoint point in stroke.StylusPoints)
            {
                minX = Math.Min(minX, point.X);
                minY = Math.Min(minY, point.Y);
                maxX = Math.Max(maxX, point.X);
                maxY = Math.Max(maxY, point.Y);
            }
            DrawingAttributes attributes = stroke.DrawingAttributes;
            double padding = Math.Max(
                attributes?.Width ?? 0, attributes?.Height ?? 0) * 0.5 + 1.0;
            return new Rect(
                minX - padding,
                minY - padding,
                maxX - minX + padding * 2,
                maxY - minY + padding * 2);
        }

        private void RectangleSelectionInputLayer_MouseDown(
            object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || e.StylusDevice != null)
                return;
            Point point = RectangleSelectionPointToCanvas(e.GetPosition(RectangleSelectionInputLayer));
            if (!BeginRectangleSelection(point))
                return;
            _rectangleSelectionMouseActive = true;
            RectangleSelectionInputLayer.CaptureMouse();
            e.Handled = true;
        }

        private void RectangleSelectionInputLayer_MouseMove(
            object sender, MouseEventArgs e)
        {
            if (!_rectangleSelectionMouseActive) return;
            if (e.LeftButton != MouseButtonState.Pressed)
            {
                EndRectangleSelection(commit: false);
                return;
            }
            UpdateRectangleSelection(RectangleSelectionPointToCanvas(
                e.GetPosition(RectangleSelectionInputLayer)));
            e.Handled = true;
        }

        private void RectangleSelectionInputLayer_MouseUp(
            object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || !_rectangleSelectionMouseActive)
                return;
            UpdateRectangleSelection(RectangleSelectionPointToCanvas(
                e.GetPosition(RectangleSelectionInputLayer)));
            e.Handled = true;
            EndRectangleSelection(commit: true);
        }

        private void RectangleSelectionInputLayer_LostMouseCapture(
            object sender, MouseEventArgs e)
        {
            if (_rectangleSelectionMouseActive)
                EndRectangleSelection(commit: false);
        }

        private void RectangleSelectionInputLayer_TouchDown(
            object sender, TouchEventArgs e)
        {
            if (_isVideoPresenterSpecialMode)
            {
                var boothContainer = VideoPresenterSpecialModeContainer ?? (IInputElement)inkCanvas;
                bool boothHandled = BeginBoothDirectTouchContact(e.TouchDevice.Id,
                    e.GetTouchPoint(boothContainer).Position);
                if (boothHandled || _isBoothDirectTouchGestureActive)
                {
                    EndRectangleSelection(commit: false);
                    inkCanvas?.CaptureTouch(e.TouchDevice);
                    e.Handled = true;
                    return;
                }
            }
            if (_rectangleSelectionTouchId >= 0) return;
            Point point = RectangleSelectionPointToCanvas(
                e.GetTouchPoint(RectangleSelectionInputLayer).Position);
            if (!BeginRectangleSelection(point)) return;
            _rectangleSelectionTouchId = e.TouchDevice.Id;
            RectangleSelectionInputLayer.CaptureTouch(e.TouchDevice);
            e.Handled = true;
        }

        private void RectangleSelectionInputLayer_TouchMove(
            object sender, TouchEventArgs e)
        {
            if (_isVideoPresenterSpecialMode && _boothTouchContacts != null
                && _boothTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id) >= 0)
            {
                var boothContainer = VideoPresenterSpecialModeContainer ?? (IInputElement)inkCanvas;
                if (MoveBoothDirectTouchContact(e.TouchDevice.Id,
                        e.GetTouchPoint(boothContainer).Position))
                {
                    e.Handled = true;
                    return;
                }
            }
            if (_rectangleSelectionTouchId != e.TouchDevice.Id) return;
            UpdateRectangleSelection(RectangleSelectionPointToCanvas(
                e.GetTouchPoint(RectangleSelectionInputLayer).Position));
            e.Handled = true;
        }

        private void RectangleSelectionInputLayer_TouchUp(
            object sender, TouchEventArgs e)
        {
            if (_isVideoPresenterSpecialMode && _boothTouchContacts != null
                && _boothTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id) >= 0)
            {
                bool wasGestureActive = _isBoothDirectTouchGestureActive;
                EndBoothDirectTouchContact(e.TouchDevice.Id);
                if (wasGestureActive)
                {
                    inkCanvas?.ReleaseTouchCapture(e.TouchDevice);
                    e.Handled = true;
                    return;
                }
            }
            if (_rectangleSelectionTouchId != e.TouchDevice.Id) return;
            UpdateRectangleSelection(RectangleSelectionPointToCanvas(
                e.GetTouchPoint(RectangleSelectionInputLayer).Position));
            e.Handled = true;
            EndRectangleSelection(commit: true);
        }

        private void RectangleSelectionInputLayer_LostTouchCapture(
            object sender, TouchEventArgs e)
        {
            if (_rectangleSelectionTouchId == e.TouchDevice.Id)
                EndRectangleSelection(commit: false);
        }

        private void RectangleSelectionInputLayer_StylusDown(
            object sender, StylusDownEventArgs e)
        {
            if (_rectangleSelectionStylusId >= 0
                || IsTouchStylusDevice(e.StylusDevice))
                return;
            Point point = RectangleSelectionPointToCanvas(
                e.GetPosition(RectangleSelectionInputLayer));
            if (!BeginRectangleSelection(point)) return;
            _rectangleSelectionStylusId = e.StylusDevice.Id;
            RectangleSelectionInputLayer.CaptureStylus();
            e.Handled = true;
        }

        private void RectangleSelectionInputLayer_StylusMove(
            object sender, StylusEventArgs e)
        {
            if (_rectangleSelectionStylusId != e.StylusDevice.Id) return;
            UpdateRectangleSelection(RectangleSelectionPointToCanvas(
                e.GetPosition(RectangleSelectionInputLayer)));
            e.Handled = true;
        }

        private void RectangleSelectionInputLayer_StylusUp(
            object sender, StylusEventArgs e)
        {
            if (_rectangleSelectionStylusId != e.StylusDevice.Id) return;
            UpdateRectangleSelection(RectangleSelectionPointToCanvas(
                e.GetPosition(RectangleSelectionInputLayer)));
            e.Handled = true;
            EndRectangleSelection(commit: true);
        }

        private void RectangleSelectionInputLayer_LostStylusCapture(
            object sender, StylusEventArgs e)
        {
            if (_rectangleSelectionStylusId == e.StylusDevice.Id)
                EndRectangleSelection(commit: false);
        }

        private void UpdateSelectionOptionsPopupPlacementTarget()
        {
            if (SelectionOptionsPopup == null) return;
            bool boardToolbarActive = currentMode == 1 || _isVideoPresenterSpecialMode;
            FrameworkElement primary = boardToolbarActive
                ? FindView("board.select") as FrameworkElement
                : SymbolIconSelect;
            FrameworkElement fallback = boardToolbarActive
                ? SymbolIconSelect
                : FindView("board.select") as FrameworkElement;

            FrameworkElement target = primary?.IsVisible == true ? primary : fallback;
            if (target == null) target = primary ?? fallback;
            if (target != null)
                SelectionOptionsPopup.PlacementTarget = target;
        }

        private void ToggleSelectionOptionsPopup()
        {
            if (SelectionOptionsPopup == null || SelectionOptionsPopupContent == null) return;
            UpdateSelectionOptionsPopupPlacementTarget();
            if (AnimationsHelper.IsPopupTargetingOpen(SelectionOptionsPopup))
            {
                AnimationsHelper.HidePopupWithSlideAndFade(SelectionOptionsPopup);
            }
            else
            {
                ShowSelectionOptionsPopup();
            }
        }

        private void ShowSelectionOptionsPopup()
        {
            if (SelectionOptionsPopup == null || SelectionOptionsPopupContent == null) return;
            UpdateSelectionOptionsPopupPlacementTarget();
            AttachSelectionOptionsPopupEvents();
            SyncSelectionOptionsToggleStates();
            SelectionOptionsPopup.IsOpen = false;
            AnimationsHelper.ShowPopupWithSlideAndFade(SelectionOptionsPopup);
            _popupManager?.BringToFront(SelectionOptionsPopup);
        }

        private void SyncSelectionOptionsToggleStates()
        {
            if (SelectionOptionsPopupContent == null) return;
            _isSyncingSelectionOptionsToggles = true;
            try
            {
                bool rectangleMode = Settings?.Gesture?.UseRectangleSelection ?? false;
                if (SelectionOptionsPopupContent.LassoModeButton != null)
                    SelectionOptionsPopupContent.LassoModeButton.IsChecked = !rectangleMode;
                if (SelectionOptionsPopupContent.RectangleModeButton != null)
                {
                    SelectionOptionsPopupContent.RectangleModeButton.IsEnabled = true;
                    SelectionOptionsPopupContent.RectangleModeButton.IsChecked = rectangleMode;
                }
                SelectionOptionsPopupContent.SetGestureOptionsVisible(true);
                if (SelectionOptionsPopupContent.TwoFingerZoomToggle != null)
                    SelectionOptionsPopupContent.TwoFingerZoomToggle.IsOn =
                        Settings?.Gesture?.IsEnableTwoFingerZoomOnSelection ?? true;
                if (SelectionOptionsPopupContent.TwoFingerRotationToggle != null)
                    SelectionOptionsPopupContent.TwoFingerRotationToggle.IsOn =
                        Settings?.Gesture?.IsEnableTwoFingerRotationOnSelection ?? false;
            }
            finally
            {
                _isSyncingSelectionOptionsToggles = false;
            }
            UpdateRectangleSelectionInputLayerState();
        }

        private void AttachSelectionOptionsPopupEvents()
        {
            if (_selectionOptionsPopupEventsAttached || SelectionOptionsPopupContent == null) return;

            if (SelectionOptionsPopupContent.CloseButtonControl != null)
            {
                SelectionOptionsPopupContent.CloseButtonControl.Click += (s, e) =>
                    AnimationsHelper.HidePopupWithSlideAndFade(SelectionOptionsPopup);
            }
            if (SelectionOptionsPopupContent.SelectAllButton != null)
            {
                SelectionOptionsPopupContent.SelectAllButton.Click += (s, e) =>
                {
                    SelectAllValidStrokes();
                    AnimationsHelper.HidePopupWithSlideAndFade(SelectionOptionsPopup);
                };
            }
            if (SelectionOptionsPopupContent.LassoModeButton != null)
                SelectionOptionsPopupContent.LassoModeButton.Click +=
                    SelectionOptionsMode_Click;
            if (SelectionOptionsPopupContent.RectangleModeButton != null)
                SelectionOptionsPopupContent.RectangleModeButton.Click +=
                    SelectionOptionsMode_Click;
            if (SelectionOptionsPopupContent.TwoFingerZoomToggle != null)
                SelectionOptionsPopupContent.TwoFingerZoomToggle.Toggled += SelectionTwoFingerZoom_Toggled;
            if (SelectionOptionsPopupContent.TwoFingerRotationToggle != null)
                SelectionOptionsPopupContent.TwoFingerRotationToggle.Toggled += SelectionTwoFingerRotation_Toggled;

            _selectionOptionsPopupEventsAttached = true;
        }

        private void SelectionOptionsMode_Click(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSelectionOptionsToggles || Settings?.Gesture == null)
                return;
            Settings.Gesture.UseRectangleSelection = ReferenceEquals(
                sender, SelectionOptionsPopupContent?.RectangleModeButton);
            UpdateRectangleSelectionInputLayerState();
            SaveSettingsToFile();
            AnimationsHelper.HidePopupWithSlideAndFade(SelectionOptionsPopup);
        }

        private void SelectionTwoFingerZoom_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSelectionOptionsToggles || Settings?.Gesture == null) return;
            if (sender is not Ink_Canvas.Controls.SettingsSwitch toggle) return;
            Settings.Gesture.IsEnableTwoFingerZoomOnSelection = toggle.IsOn;
            UpdateSelectionOverlayHandleVisibility();
            SaveSettingsToFile();
        }

        private void SelectionTwoFingerRotation_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isSyncingSelectionOptionsToggles || Settings?.Gesture == null) return;
            if (sender is not Ink_Canvas.Controls.SettingsSwitch toggle) return;
            Settings.Gesture.IsEnableTwoFingerRotationOnSelection = toggle.IsOn;
            UpdateSelectionOverlayHandleVisibility();
            SaveSettingsToFile();
        }

        internal void UpdateSelectionOverlayHandleVisibility()
        {
            if (ImageSelectionOverlay == null) return;
            bool isTouch = _lastCanvasPointerSource == CanvasPointerCursorSource.Touch;
            bool showCorners = !isTouch || !(Settings?.Gesture?.IsEnableTwoFingerZoomOnSelection ?? true);
            bool showRotation = !isTouch || !(Settings?.Gesture?.IsEnableTwoFingerRotationOnSelection ?? false);
            ImageSelectionOverlay.SetHandleVisibility(showCorners, showEdgeStretchHandles: true, showRotation);
        }

        internal void SelectAllValidStrokes()
        {
            if (inkCanvas == null || TryBlockFrozenPageMutation("全选墨迹")) return;
            var validStrokes = new StrokeCollection();
            foreach (var stroke in inkCanvas.Strokes)
            {
                var bounds = stroke.GetBounds();
                if (!bounds.IsEmpty && bounds.Width > 0 && bounds.Height > 0)
                    validStrokes.Add(stroke);
            }

            if (validStrokes.Count > 0 && inkCanvas.GetSelectedStrokes().Count == validStrokes.Count)
            {
                ClearAllSelection();
                return;
            }

            inkCanvas.Select(validStrokes);
            ResetOrientedSelectionBox();
            UpdateCompositeSelectionOverlay();
        }

        private bool _isSelectionWheelGesture;
        private DispatcherTimer _selectionWheelCommitTimer;
        private static readonly TimeSpan SelectionWheelCommitDelay = TimeSpan.FromMilliseconds(260);

        internal bool HasActiveInkSelection =>
            inkCanvas != null && (inkCanvas.GetSelectedStrokes()?.Count ?? 0) > 0;

        private Point GetCurrentSelectionCenter(out Rect currentBounds)
        {
            currentBounds = _hasOrientedSelectionBox && _selectionBoxWidth > 0 && _selectionBoxHeight > 0
                ? GetOrientedSelectionScreenBounds()
                : GetCompositeSelectionBounds();
            if (_hasOrientedSelectionBox && _selectionBoxWidth > 0 && _selectionBoxHeight > 0)
                return _selectionBoxCenter;
            if (!currentBounds.IsEmpty && currentBounds.Width > 0 && currentBounds.Height > 0)
                return new Point(currentBounds.Left + currentBounds.Width * 0.5,
                    currentBounds.Top + currentBounds.Height * 0.5);
            return new Point(0, 0);
        }

        private void ScheduleSelectionWheelCommit()
        {
            if (Dispatcher == null) return;
            _selectionWheelCommitTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = SelectionWheelCommitDelay
            };
            _selectionWheelCommitTimer.Interval = SelectionWheelCommitDelay;
            _selectionWheelCommitTimer.Stop();
            _selectionWheelCommitTimer.Tick -= SelectionWheelCommitTimer_Tick;
            _selectionWheelCommitTimer.Tick += SelectionWheelCommitTimer_Tick;
            _selectionWheelCommitTimer.Start();
        }

        private void SelectionWheelCommitTimer_Tick(object sender, EventArgs e)
        {
            CommitSelectionWheelGesture();
        }

        internal void CommitSelectionWheelGesture()
        {
            _selectionWheelCommitTimer?.Stop();
            if (!_isSelectionWheelGesture) return;
            _isSelectionWheelGesture = false;
            CommitCompositeTransformHistory();
        }

        /// <summary>
        /// 套索/框选选中墨迹后，鼠标滚轮不再移动/缩放整个画布，而是直接控制当前选中内容：
        /// 普通滚轮上下移动、Shift/横向滚轮左右移动、Ctrl+滚轮缩放、Alt+滚轮旋转。
        /// </summary>
        internal bool TryHandleSelectionWheel(int delta, bool horizontal, bool control, bool alt, Point canvasPointer)
        {
            if (!HasActiveInkSelection) return false;
            if (delta == 0 || IsCurrentPageFrozen) return true;
            if (_isBoardTouchpadGesture) EndBoardTouchpadGesture();
            if (_selectionPreviewSessionActive && !_isSelectionWheelGesture) return true;

            if (!_isSelectionWheelGesture)
            {
                PrepareCompositeTransformBaseline();
                BeginCompositeSelectionPreview();
                _isSelectionWheelGesture = true;
            }

            Point selectionCenter = GetCurrentSelectionCenter(out Rect selectionBounds);
            Vector translation = default;
            double scale = 1.0;
            double rotationDegrees = 0.0;
            Point pivot = selectionCenter;

            if (control)
            {
                scale = Math.Pow(1.1, Math.Clamp(delta / 120.0, -4, 4));
                if (double.IsFinite(canvasPointer.X) && double.IsFinite(canvasPointer.Y) && !selectionBounds.IsEmpty)
                {
                    Rect anchorBounds = selectionBounds;
                    anchorBounds.Inflate(24.0, 24.0);
                    if (anchorBounds.Contains(canvasPointer))
                        pivot = canvasPointer;
                }
            }
            else if (alt)
            {
                rotationDegrees = Math.Clamp(delta / 120.0, -4, 4) * 5.0;
                pivot = selectionCenter;
            }
            else
            {
                var lines = SystemParameters.WheelScrollLines;
                double pageHeight = inkCanvas != null && inkCanvas.ActualHeight > 0 ? inkCanvas.ActualHeight : 1080.0;
                double distance = delta / 120.0 * (lines < 0 ? pageHeight : lines * 16.0);
                translation = horizontal ? new Vector(-distance, 0) : new Vector(0, distance);
            }

            ApplyCompositeSelectionTransformStep(
                translation,
                scale,
                rotationDegrees,
                pivot,
                allowTranslate: true,
                allowZoom: true,
                allowRotate: true);
            ScheduleSelectionWheelCommit();
            return true;
        }

        internal bool TryHandleSelectionTouchpadDelta(Matrix canvasDelta)
        {
            if (!HasActiveInkSelection) return false;
            if (IsCurrentPageFrozen || canvasDelta.IsIdentity || !IsFiniteCanvasGestureMatrix(canvasDelta))
                return true;
            if (_isBoardTouchpadGesture) EndBoardTouchpadGesture();
            if (_selectionPreviewSessionActive && !_isSelectionWheelGesture) return true;

            if (!_isSelectionWheelGesture)
            {
                PrepareCompositeTransformBaseline();
                BeginCompositeSelectionPreview();
                _isSelectionWheelGesture = true;
            }

            Point selectionCenter = GetCurrentSelectionCenter(out _);
            double det = canvasDelta.M11 * canvasDelta.M22 - canvasDelta.M12 * canvasDelta.M21;
            double scale = double.IsFinite(det) && det > 1e-12 ? Math.Sqrt(det) : 1.0;
            double rotationDegrees = Math.Atan2(canvasDelta.M12, canvasDelta.M11) * (180.0 / Math.PI);
            Vector translation = canvasDelta.Transform(selectionCenter) - selectionCenter;

            ApplyCompositeSelectionTransformStep(
                translation,
                scale,
                rotationDegrees,
                selectionCenter,
                allowTranslate: true,
                allowZoom: true,
                allowRotate: true);
            ScheduleSelectionWheelCommit();
            return true;
        }

        internal void ApplySelectionTwoFingerTransform(Vector translation, double scale, double rotationDegrees, Point pivotCanvas)
        {
            bool enableTranslate = true;
            bool enableZoom = Settings?.Gesture?.IsEnableTwoFingerZoomOnSelection ?? true;
            bool enableRotate = Settings?.Gesture?.IsEnableTwoFingerRotationOnSelection ?? false;
            ApplyCompositeSelectionTransformStep(
                translation,
                scale,
                rotationDegrees,
                pivotCanvas,
                enableTranslate,
                enableZoom,
                enableRotate);
        }

        internal void ApplyCompositeSelectionTransformStep(
            Vector translation,
            double scale,
            double rotationDegrees,
            Point pivotCanvas,
            bool allowTranslate,
            bool allowZoom,
            bool allowRotate)
        {
            if (inkCanvas == null || TryBlockFrozenPageMutation("移动或缩放墨迹")) return;

            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            bool hasStrokes = selectedStrokes != null && selectedStrokes.Count > 0;
            bool hasElements = _selectedElements.Count > 0;
            if (!hasStrokes && !hasElements) return;

            if (!allowTranslate && !allowZoom && !allowRotate) return;

            var matrix = Matrix.Identity;
            bool applyScale = allowZoom && double.IsFinite(scale) && scale > 0.01 && Math.Abs(scale - 1.0) > 1e-5;
            bool applyRotate = allowRotate && double.IsFinite(rotationDegrees) && Math.Abs(rotationDegrees) > 1e-4;
            bool applyTranslate = allowTranslate && (Math.Abs(translation.X) > 1e-5 || Math.Abs(translation.Y) > 1e-5);

            if (applyScale)
                matrix.ScaleAt(scale, scale, pivotCanvas.X, pivotCanvas.Y);
            if (applyRotate)
                matrix.RotateAt(rotationDegrees, pivotCanvas.X, pivotCanvas.Y);
            if (applyTranslate)
                matrix.Translate(translation.X, translation.Y);
            if (matrix.IsIdentity) return;

            bool deferred = HasDeferredSelectionPreview;
            if (!deferred)
                EnsureOrientedSelectionBox(GetCompositeSelectionBounds());
            else
                EnsureOrientedSelectionBox(_compositeTransformInitialBounds);

            var previousCommitType = _currentCommitType;
            var previousApplying = _isApplyingCanvasGesture;
            _currentCommitType = CommitReason.CodeInput;
            _isApplyingCanvasGesture = true;
            _gpuInkHost?.BeginBatchUpdate();
            try
            {
                if (hasStrokes)
                {
                    if (deferred)
                    {
                        _pendingCompositeStrokeMatrix = Matrix.Multiply(_pendingCompositeStrokeMatrix, matrix);
                        if (applyScale)
                        {
                            _pendingCompositeStrokeScaleX *= scale;
                            _pendingCompositeStrokeScaleY *= scale;
                        }
                        if (applyRotate)
                            _pendingCompositeStrokeTipRotation += rotationDegrees;
                        UpdateDeferredSelectionPreview(_pendingCompositeStrokeMatrix);
                    }
                    else
                    {
                        bool hasLinear = HasNonIdentityLinearTransform(matrix);
                        foreach (var stroke in selectedStrokes)
                        {
                            stroke.Transform(matrix, false);
                            if (hasLinear)
                                TransformStrokeDrawingAttributes(stroke, matrix);
                        }
                        UpdateGestureCircleGeometry(selectedStrokes);
                    }
                }

                if (hasElements)
                {
                    foreach (var elem in _selectedElements)
                    {
                        if (elem?.RenderTransform is not TransformGroup tg) continue;
                        var st = tg.Children.OfType<ScaleTransform>().FirstOrDefault();
                        var rt = tg.Children.OfType<RotateTransform>().FirstOrDefault();
                        var tt = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
                        if (st == null || tt == null) continue;

                        var (ox, oy, visW, visH) = GetElementVisualBox(elem);
                        double left = InkCanvas.GetLeft(elem); if (double.IsNaN(left)) left = 0;
                        double top = InkCanvas.GetTop(elem); if (double.IsNaN(top)) top = 0;
                        Point centerCanvas = new Point(
                            left + tt.X + (ox + visW / 2) * st.ScaleX,
                            top + tt.Y + (oy + visH / 2) * st.ScaleY);
                        Point newCenter = matrix.Transform(centerCanvas);

                        if (applyScale)
                        {
                            st.ScaleX = Math.Clamp(st.ScaleX * scale, 0.05, 20.0);
                            st.ScaleY = Math.Clamp(st.ScaleY * scale, 0.05, 20.0);
                        }
                        if (applyRotate && rt != null)
                        {
                            rt.Angle = (rt.Angle + rotationDegrees) % 360.0;
                        }
                        tt.X = newCenter.X - (left + (ox + visW / 2) * st.ScaleX);
                        tt.Y = newCenter.Y - (top + (oy + visH / 2) * st.ScaleY);
                        if (rt != null)
                        {
                            rt.CenterX = (ox + visW / 2) * st.ScaleX;
                            rt.CenterY = (oy + visH / 2) * st.ScaleY;
                        }
                    }
                }
            }
            finally
            {
                _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                _isApplyingCanvasGesture = previousApplying;
                _currentCommitType = previousCommitType;
            }

            if (_hasOrientedSelectionBox)
            {
                _selectionBoxCenter = matrix.Transform(_selectionBoxCenter);
                if (applyScale)
                {
                    _selectionBoxWidth = Math.Max(15.0, _selectionBoxWidth * scale);
                    _selectionBoxHeight = Math.Max(15.0, _selectionBoxHeight * scale);
                }
                if (applyRotate)
                {
                    _selectionBoxAngle = (_selectionBoxAngle + rotationDegrees) % 360.0;
                }
            }

            ApplySelectedInkHighlightStepMatrix(matrix);
            UpdateCompositeSelectionOverlay(rebuildHighlight: false);
        }

        private bool IsAnySelectionTwoFingerGestureEnabled() => true;

        private void AttachSelectionCanvasTouchEvents()
        {
            if (_selectionCanvasEventsAttached || inkCanvas == null) return;
            inkCanvas.LostTouchCapture += (s, e) =>
            {
                if (_selectionCanvasTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id) >= 0)
                    EndSelectionCanvasTouchContact(e.TouchDevice, releaseCapture: false);
            };
            _selectionCanvasEventsAttached = true;
        }

        private bool TryHandleSelectionCanvasTouchDown(TouchEventArgs e)
        {
            if (inkCanvas == null || _isVideoPresenterSpecialMode || IsBoardRoamingMode) return false;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.Select && !_isSelectionTwoFingerGestureActive)
                return false;

            var selectedStrokes = inkCanvas.GetSelectedStrokes();
            bool hasSelection = (selectedStrokes != null && selectedStrokes.Count > 0) || _selectedElements.Count > 0;
            if (!hasSelection || !IsAnySelectionTwoFingerGestureEnabled())
            {
                if (_isSelectionTwoFingerGestureActive) ResetSelectionCanvasTouchState();
                return false;
            }

            Point point = e.GetTouchPoint(inkCanvas).Position;
            // 若另一指已经在选区框内拖动，直接让位并加入选框的双指变换。
            if (ImageSelectionOverlay != null && ImageSelectionOverlay.TryJoinMoveTouch(e.TouchDevice, point))
            {
                e.Handled = true;
                return true;
            }

            AttachSelectionCanvasTouchEvents();
            int id = e.TouchDevice.Id;
            _selectionCanvasTouchDevices[id] = e.TouchDevice;
            if (_selectionCanvasTouchContacts.FindIndex(c => c.Key == id) < 0)
                _selectionCanvasTouchContacts.Add(new KeyValuePair<int, Point>(id, point));

            if (_selectionCanvasTouchContacts.Count >= 2)
            {
                if (!_isSelectionTwoFingerGestureActive)
                {
                    _isSelectionTwoFingerGestureActive = true;
                    _canvasGestureContacts.Clear();
                    CommitSelectionWheelGesture();
                    PrepareCompositeTransformBaseline();
                    BeginCompositeSelectionPreview();
                    foreach (var contact in _selectionCanvasTouchContacts)
                    {
                        if (_selectionCanvasTouchDevices.TryGetValue(contact.Key, out var contactDevice) && contactDevice != null)
                        {
                            try { inkCanvas.CaptureTouch(contactDevice); } catch { }
                        }
                    }
                }
                else
                {
                    inkCanvas.CaptureTouch(e.TouchDevice);
                }
                e.Handled = true;
                return true;
            }

            // 单指落在选框外：不吞事件，保留点空白取消选中 / 重新套索。
            return false;
        }

        private bool TryHandleSelectionCanvasTouchMove(TouchEventArgs e)
        {
            int index = _selectionCanvasTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id);
            if (index < 0) return false;

            Point point = e.GetTouchPoint(inkCanvas).Position;
            if (!_isSelectionTwoFingerGestureActive)
            {
                _selectionCanvasTouchContacts[index] = new KeyValuePair<int, Point>(e.TouchDevice.Id, point);
                return false;
            }

            if (_selectionCanvasTouchContacts.Count >= 2 && (index == 0 || index == 1))
            {
                Point prev1 = _selectionCanvasTouchContacts[0].Value;
                Point prev2 = _selectionCanvasTouchContacts[1].Value;
                _selectionCanvasTouchContacts[index] = new KeyValuePair<int, Point>(e.TouchDevice.Id, point);
                Point curr1 = _selectionCanvasTouchContacts[0].Value;
                Point curr2 = _selectionCanvasTouchContacts[1].Value;

                Point prevMid = new Point((prev1.X + prev2.X) * 0.5, (prev1.Y + prev2.Y) * 0.5);
                Point currMid = new Point((curr1.X + curr2.X) * 0.5, (curr1.Y + curr2.Y) * 0.5);
                Vector prevVec = prev2 - prev1;
                Vector currVec = curr2 - curr1;
                double prevDist = prevVec.Length;
                double currDist = currVec.Length;
                double scale = prevDist > 1.0 && currDist > 1.0 ? currDist / prevDist : 1.0;
                double angleDelta = prevDist > 1.0 && currDist > 1.0
                    ? Vector.AngleBetween(prevVec, currVec)
                    : 0.0;
                if (angleDelta > 180) angleDelta -= 360;
                else if (angleDelta < -180) angleDelta += 360;

                ApplySelectionTwoFingerTransform(currMid - prevMid, scale, angleDelta, prevMid);
            }
            else
            {
                _selectionCanvasTouchContacts[index] = new KeyValuePair<int, Point>(e.TouchDevice.Id, point);
            }

            e.Handled = true;
            return true;
        }

        private bool TryHandleSelectionCanvasTouchUp(TouchEventArgs e)
        {
            if (_selectionCanvasTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id) < 0)
                return false;

            bool wasActive = _isSelectionTwoFingerGestureActive;
            EndSelectionCanvasTouchContact(e.TouchDevice, releaseCapture: true);
            if (wasActive)
            {
                e.Handled = true;
                return true;
            }
            return false;
        }

        private void EndSelectionCanvasTouchContact(TouchDevice device, bool releaseCapture)
        {
            if (device != null && releaseCapture)
            {
                try { inkCanvas?.ReleaseTouchCapture(device); } catch { }
            }
            if (device != null)
            {
                _selectionCanvasTouchDevices.Remove(device.Id);
                int index = _selectionCanvasTouchContacts.FindIndex(c => c.Key == device.Id);
                if (index >= 0) _selectionCanvasTouchContacts.RemoveAt(index);
            }

            if (_selectionCanvasTouchContacts.Count == 0 && _isSelectionTwoFingerGestureActive)
            {
                _isSelectionTwoFingerGestureActive = false;
                CommitCompositeTransformHistory();
            }
        }

        private void ResetSelectionCanvasTouchState()
        {
            bool wasActive = _isSelectionTwoFingerGestureActive;
            _selectionCanvasTouchContacts.Clear();
            _selectionCanvasTouchDevices.Clear();
            _isSelectionTwoFingerGestureActive = false;
            if (wasActive)
                CommitCompositeTransformHistory();
        }

        /// <summary>
        /// 抑制 WPF InkCanvas 内部原生选择修饰器（InkCanvasSelectionAdorner），
        /// 仅隐藏墨迹选中的原生把手/选择框，保持 AdornerLayer 本身可见，
        /// 避免破坏套索选择（Lasso Selection）的橡皮筋交互。
        /// </summary>
        /// <remarks>
        /// 重要：只能用 Opacity=0 隐藏，绝不能设置 Visibility=Collapsed 或 IsHitTestVisible=false。
        /// 实测（.NET 10 WPF，最小复现注入鼠标套索验证）：
        ///   - Visibility=Collapsed 或 IsHitTestVisible=false 会让 InkCanvas 的套索状态机
        ///     完全无法启动（StartLasso 不执行）——拖动无虚线反馈、松手不触发 SelectionChanged、
        ///     GetSelectedStrokes 恒为空，触屏与鼠标同时失效；
        ///   - 仅 Opacity=0 时套索功能完整（LassoHelper 的点串视觉挂在 InkPresenter 上，
        ///     不经过该 Adorner），原生选中框/把手不可见，由 ImageSelectionOverlay 接管。
        /// </remarks>
        private void SuppressNativeInkCanvasSelectionAdorners()
        {
            if (inkCanvas == null) return;
            try
            {
                if (inkCanvas.MoveEnabled) inkCanvas.MoveEnabled = false;
                if (inkCanvas.ResizeEnabled) inkCanvas.ResizeEnabled = false;
                SuppressVisualTreeAdorners(inkCanvas);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Ink] 抑制原生选择修饰器失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private void SuppressVisualTreeAdorners(DependencyObject parent)
        {
            if (parent == null) return;
            int count = VisualTreeHelper.GetChildrenCount(parent);
            for (int i = 0; i < count; i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is System.Windows.Documents.AdornerLayer adornerLayer)
                {
                    if (adornerLayer.Visibility != Visibility.Visible)
                        adornerLayer.Visibility = Visibility.Visible;
                    if (adornerLayer.Opacity < 1.0)
                        adornerLayer.Opacity = 1.0;
                    if (!adornerLayer.IsHitTestVisible)
                        adornerLayer.IsHitTestVisible = true;

                    int adornerCount = VisualTreeHelper.GetChildrenCount(adornerLayer);
                    for (int j = 0; j < adornerCount; j++)
                    {
                        var adornerChild = VisualTreeHelper.GetChild(adornerLayer, j);
                        if (adornerChild is System.Windows.Documents.Adorner adorner)
                        {
                            var typeName = adorner.GetType().Name;
                            if (typeName.Contains("SelectionAdorner") || typeName.Contains("InkCanvasSelection"))
                            {
                                // 仅用透明度隐藏；Collapsed/IsHitTestVisible=false 会杀死套索（见方法注释）
                                adorner.Opacity = 0;
                            }
                        }
                    }
                }
                else if (child is System.Windows.Documents.Adorner adorner)
                {
                    var typeName = adorner.GetType().Name;
                    if (typeName.Contains("SelectionAdorner") || typeName.Contains("InkCanvasSelection"))
                    {
                        adorner.Opacity = 0;
                    }
                }
                SuppressVisualTreeAdorners(child);
            }
        }

        public void MoveCompositeSelection(Vector delta)
        {
            if (TryBlockFrozenPageMutation("移动")) return;
            try
            {
                var strokes = inkCanvas?.GetSelectedStrokes();
                bool hasStrokes = strokes != null && strokes.Count > 0;
                bool hasElements = _selectedElements.Count > 0;
                if (!hasStrokes && !hasElements) return;

                if (_strokeTransformInitialPoints.Count == 0 && _elementInitialStates.Count == 0)
                {
                    PrepareCompositeTransformBaseline();
                }

                if (!double.IsFinite(delta.X) || !double.IsFinite(delta.Y)
                    || (Math.Abs(delta.X) < 1e-6 && Math.Abs(delta.Y) < 1e-6))
                {
                    return;
                }

                _accumulatedCompositeMoveDelta += delta;

                var translateMatrix = Matrix.Identity;
                translateMatrix.Translate(delta.X, delta.Y);
                bool deferred = HasDeferredSelectionPreview;

                var previousApplying = _isApplyingCanvasGesture;
                _isApplyingCanvasGesture = true;
                _gpuInkHost?.BeginBatchUpdate();
                try
                {
                    // 1. 增量平移墨迹（避免双指缩放抬起一指后用旧快照回弹）
                    if (hasStrokes)
                    {
                        if (deferred)
                        {
                            _pendingCompositeStrokeMatrix = Matrix.Multiply(
                                _pendingCompositeStrokeMatrix, translateMatrix);
                            UpdateDeferredSelectionPreview(_pendingCompositeStrokeMatrix);
                        }
                        else
                        {
                            foreach (var stroke in strokes)
                                stroke.Transform(translateMatrix, false);
                        }
                    }

                    // 2. 增量平移元素（同步旋转中心，确保旋转后的元素刚性平移）
                    foreach (var elem in _selectedElements)
                    {
                        if (elem?.RenderTransform is TransformGroup tg)
                        {
                            var tt = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
                            var rt = tg.Children.OfType<RotateTransform>().FirstOrDefault();
                            if (tt != null)
                            {
                                tt.X += delta.X;
                                tt.Y += delta.Y;
                                if (rt != null)
                                {
                                    rt.CenterX += delta.X;
                                    rt.CenterY += delta.Y;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                    _isApplyingCanvasGesture = previousApplying;
                }

                if (!deferred)
                    EnsureOrientedSelectionBox(GetCompositeSelectionBounds());
                else
                    EnsureOrientedSelectionBox(_compositeTransformInitialBounds);
                if (_hasOrientedSelectionBox)
                {
                    _selectionBoxCenter = new Point(_selectionBoxCenter.X + delta.X, _selectionBoxCenter.Y + delta.Y);
                }

                ApplySelectedInkHighlightStepMatrix(translateMatrix);
                UpdateCompositeSelectionOverlay(rebuildHighlight: false);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"复合移动失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        public void RotateCompositeSelection(double angleDelta)
        {
            if (TryBlockFrozenPageMutation("旋转")) return;
            try
            {
                var strokes = inkCanvas?.GetSelectedStrokes();
                bool hasStrokes = strokes != null && strokes.Count > 0;
                bool hasElements = _selectedElements.Count > 0;
                if (!hasStrokes && !hasElements) return;

                if (_compositeTransformInitialBounds.IsEmpty || _initialSelectionBoxWidth <= 0 || _initialSelectionBoxHeight <= 0 || (_strokeTransformInitialPoints.Count == 0 && _elementInitialStates.Count == 0))
                {
                    PrepareCompositeTransformBaseline();
                }

                _accumulatedCompositeRotateAngle += angleDelta;

                var center = _initialSelectionBoxCenter;

                var matrix = new Matrix();
                matrix.RotateAt(_accumulatedCompositeRotateAngle, center.X, center.Y);
                bool deferred = HasDeferredSelectionPreview;

                var previousApplying = _isApplyingCanvasGesture;
                _isApplyingCanvasGesture = true;
                _gpuInkHost?.BeginBatchUpdate();
                try
                {
                    // 1. 旋转墨迹
                    if (hasStrokes)
                    {
                        if (deferred)
                        {
                            _pendingCompositeStrokeMatrix = matrix;
                            _pendingCompositeStrokeTipRotation = _accumulatedCompositeRotateAngle;
                            UpdateDeferredSelectionPreview(matrix);
                        }
                        else
                        {
                            foreach (var stroke in strokes)
                            {
                                if (!_strokeTransformInitialPoints.TryGetValue(stroke, out var initialPoints))
                                    continue;
                                var newPoints = new StylusPointCollection(initialPoints.Description, initialPoints.Count);
                                for (int i = 0; i < initialPoints.Count; i++)
                                {
                                    var pt = matrix.Transform(new Point(initialPoints[i].X, initialPoints[i].Y));
                                    var sp = initialPoints[i];
                                    sp.X = (float)pt.X;
                                    sp.Y = (float)pt.Y;
                                    newPoints.Add(sp);
                                }
                                stroke.StylusPoints = newPoints;
                                if (stroke is FilledGlyphStroke glyph
                                    && StrokeTransformInitialGeometries.TryGetValue(glyph, out var initialGeom))
                                {
                                    glyph.ApplyGeometryFromBaseline(initialGeom, matrix);
                                }
                                if (_strokeTransformInitialAttributes.TryGetValue(stroke, out var initialAttrs))
                                    TransformStrokeDrawingAttributes(stroke, matrix, initialAttrs);
                            }
                        }
                    }

                    // 2. 旋转元素：公转围绕 Center，自转增加角度
                    foreach (var (elem, snapshot) in _elementInitialStates)
                    {
                        if (elem.RenderTransform is TransformGroup tg)
                        {
                            var st = tg.Children.OfType<ScaleTransform>().FirstOrDefault();
                            var tt = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
                            var rt = tg.Children.OfType<RotateTransform>().FirstOrDefault();

                            if (tt != null && rt != null)
                            {
                                Point newCenter = matrix.Transform(snapshot.VisualCenterCanvas);

                                var (ox, oy, visW, visH) = GetElementVisualBox(elem);
                                double curSx = st?.ScaleX ?? snapshot.ScaleX;
                                double curSy = st?.ScaleY ?? snapshot.ScaleY;
                                double preRotationCenterX = snapshot.BaseLeft + (ox + visW / 2) * curSx;
                                double preRotationCenterY = snapshot.BaseTop + (oy + visH / 2) * curSy;

                                tt.X = newCenter.X - preRotationCenterX;
                                tt.Y = newCenter.Y - preRotationCenterY;

                                rt.Angle = (snapshot.RotateAngle + _accumulatedCompositeRotateAngle) % 360.0;
                            }
                        }
                    }
                }
                finally
                {
                    _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                    _isApplyingCanvasGesture = previousApplying;
                }

                _selectionBoxCenter = _initialSelectionBoxCenter;
                _selectionBoxWidth = _initialSelectionBoxWidth;
                _selectionBoxHeight = _initialSelectionBoxHeight;
                _selectionBoxAngle = (_initialSelectionBoxAngle + _accumulatedCompositeRotateAngle) % 360.0;
                _hasOrientedSelectionBox = _initialSelectionBoxWidth > 0 && _initialSelectionBoxHeight > 0;

                ApplySelectedInkHighlightFromBaseline(matrix);
                UpdateCompositeSelectionOverlay(rebuildHighlight: false);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"复合旋转失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        public void ResizeCompositeSelectionByCorner(Vector canvasDelta, ImageResizeCorner corner, bool lockAspect)
        {
            if (TryBlockFrozenPageMutation("缩放")) return;
            try
            {
                var strokes = inkCanvas?.GetSelectedStrokes();
                bool hasStrokes = strokes != null && strokes.Count > 0;
                bool hasElements = _selectedElements.Count > 0;
                if (!hasStrokes && !hasElements) return;

                if (_initialSelectionBoxWidth <= 0 || _initialSelectionBoxHeight <= 0 || (_strokeTransformInitialPoints.Count == 0 && _elementInitialStates.Count == 0))
                {
                    PrepareCompositeTransformBaseline();
                }

                if (_initialSelectionBoxWidth <= 0 || _initialSelectionBoxHeight <= 0)
                {
                    return;
                }

                if (_activeCompositeResizeCorner != corner)
                {
                    _activeCompositeResizeCorner = corner;
                }

                _accumulatedCompositeResizeDelta += canvasDelta;

                double origW = _initialSelectionBoxWidth;
                double origH = _initialSelectionBoxHeight;
                double angle = _initialSelectionBoxAngle;
                Vector local = CanvasVectorToLocal(_accumulatedCompositeResizeDelta, angle);

                double newW = origW;
                double newH = origH;
                Point pivotLocal = new Point(0, 0);

                switch (corner)
                {
                    case ImageResizeCorner.TopLeft:
                        newW = origW - local.X;
                        newH = origH - local.Y;
                        pivotLocal = new Point(origW * 0.5, origH * 0.5);
                        break;
                    case ImageResizeCorner.TopRight:
                        newW = origW + local.X;
                        newH = origH - local.Y;
                        pivotLocal = new Point(-origW * 0.5, origH * 0.5);
                        break;
                    case ImageResizeCorner.BottomLeft:
                        newW = origW - local.X;
                        newH = origH + local.Y;
                        pivotLocal = new Point(origW * 0.5, -origH * 0.5);
                        break;
                    case ImageResizeCorner.BottomRight:
                        newW = origW + local.X;
                        newH = origH + local.Y;
                        pivotLocal = new Point(-origW * 0.5, -origH * 0.5);
                        break;
                    case ImageResizeCorner.Top:
                        newW = origW;
                        newH = origH - local.Y;
                        pivotLocal = new Point(0, origH * 0.5);
                        break;
                    case ImageResizeCorner.Bottom:
                        newW = origW;
                        newH = origH + local.Y;
                        pivotLocal = new Point(0, -origH * 0.5);
                        break;
                    case ImageResizeCorner.Left:
                        newW = origW - local.X;
                        newH = origH;
                        pivotLocal = new Point(origW * 0.5, 0);
                        break;
                    case ImageResizeCorner.Right:
                        newW = origW + local.X;
                        newH = origH;
                        pivotLocal = new Point(-origW * 0.5, 0);
                        break;
                }

                const double minDimension = 15.0;
                bool isCorner = ImageSelectionOverlay.IsCornerHandle(corner);
                double scaleX;
                double scaleY;

                if (isCorner || lockAspect)
                {
                    double uniform = Math.Min(newW / origW, newH / origH);
                    double minUniform = Math.Min(1.0, Math.Max(0.05, minDimension / Math.Max(origW, origH)));
                    uniform = Math.Max(minUniform, uniform);
                    scaleX = uniform;
                    scaleY = uniform;
                    newW = origW * uniform;
                    newH = origH * uniform;
                }
                else
                {
                    if (corner == ImageResizeCorner.Top || corner == ImageResizeCorner.Bottom)
                    {
                        newH = Math.Max(minDimension, newH);
                        newW = origW;
                    }
                    else
                    {
                        newW = Math.Max(minDimension, newW);
                        newH = origH;
                    }
                    scaleX = newW / origW;
                    scaleY = newH / origH;
                }

                if (!double.IsFinite(scaleX) || !double.IsFinite(scaleY) || scaleX <= 0 || scaleY <= 0)
                {
                    return;
                }

                var matrix = Matrix.Identity;
                matrix.Translate(-_initialSelectionBoxCenter.X, -_initialSelectionBoxCenter.Y);
                matrix.Rotate(-angle);
                matrix.ScaleAt(scaleX, scaleY, pivotLocal.X, pivotLocal.Y);
                matrix.Rotate(angle);
                matrix.Translate(_initialSelectionBoxCenter.X, _initialSelectionBoxCenter.Y);
                bool deferred = HasDeferredSelectionPreview;

                var previousApplying = _isApplyingCanvasGesture;
                _isApplyingCanvasGesture = true;
                _gpuInkHost?.BeginBatchUpdate();
                try
                {
                    // 1. 缩放墨迹
                    if (hasStrokes)
                    {
                        if (deferred)
                        {
                            _pendingCompositeStrokeMatrix = matrix;
                            _pendingCompositeStrokeScaleX = scaleX;
                            _pendingCompositeStrokeScaleY = scaleY;
                            UpdateDeferredSelectionPreview(matrix);
                        }
                        else
                        {
                            foreach (var stroke in strokes)
                            {
                                if (!_strokeTransformInitialPoints.TryGetValue(stroke, out var initialPoints))
                                    continue;
                                var newPoints = new StylusPointCollection(initialPoints.Description, initialPoints.Count);
                                for (int i = 0; i < initialPoints.Count; i++)
                                {
                                    var pt = matrix.Transform(new Point(initialPoints[i].X, initialPoints[i].Y));
                                    var sp = initialPoints[i];
                                    sp.X = (float)pt.X;
                                    sp.Y = (float)pt.Y;
                                    newPoints.Add(sp);
                                }
                                stroke.StylusPoints = newPoints;
                                if (stroke is FilledGlyphStroke glyph
                                    && StrokeTransformInitialGeometries.TryGetValue(glyph, out var initialGeom))
                                {
                                    glyph.ApplyGeometryFromBaseline(initialGeom, matrix);
                                }
                                if (_strokeTransformInitialAttributes.TryGetValue(stroke, out var initialAttrs))
                                    TransformStrokeDrawingAttributes(stroke, matrix, initialAttrs);
                            }
                        }
                    }

                    // 2. 缩放所有元素（尺寸变大 + 中心位移以锁定相对位置）
                    foreach (var (elem, snapshot) in _elementInitialStates)
                    {
                        if (elem.RenderTransform is TransformGroup tg)
                        {
                            var st = tg.Children.OfType<ScaleTransform>().FirstOrDefault();
                            var tt = tg.Children.OfType<TranslateTransform>().FirstOrDefault();
                            var rt = tg.Children.OfType<RotateTransform>().FirstOrDefault();

                            if (st != null && tt != null)
                            {
                                st.ScaleX = snapshot.ScaleX * scaleX;
                                st.ScaleY = snapshot.ScaleY * scaleY;

                                Point newCenter = matrix.Transform(snapshot.VisualCenterCanvas);

                                var (ox, oy, visW, visH) = GetElementVisualBox(elem);
                                double preRotationCenterX = snapshot.BaseLeft + (ox + visW / 2) * st.ScaleX;
                                double preRotationCenterY = snapshot.BaseTop + (oy + visH / 2) * st.ScaleY;

                                tt.X = newCenter.X - preRotationCenterX;
                                tt.Y = newCenter.Y - preRotationCenterY;

                                if (rt != null)
                                {
                                    rt.CenterX = (ox + visW / 2) * st.ScaleX;
                                    rt.CenterY = (oy + visH / 2) * st.ScaleY;
                                }
                            }
                        }
                    }
                }
                finally
                {
                    _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                    _isApplyingCanvasGesture = previousApplying;
                }

                _selectionBoxCenter = matrix.Transform(_initialSelectionBoxCenter);
                _selectionBoxWidth = newW;
                _selectionBoxHeight = newH;
                _selectionBoxAngle = angle;
                _hasOrientedSelectionBox = true;

                ApplySelectedInkHighlightFromBaseline(matrix);
                UpdateCompositeSelectionOverlay(rebuildHighlight: false);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"复合缩放失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        #endregion
    }
}
