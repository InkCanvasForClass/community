using Ink_Canvas.Helpers;
using Ink_Canvas.UInk;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        #region Floating Bar Control

        /// <summary>
        /// 处理形状绘制按钮的鼠标抬起事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当形状绘制按钮被点击时：
        /// 1. 重置之前按下的面板背景
        /// 2. 检查是否是浮动栏按钮且不是当前按下的对象
        /// 3. 如果形状绘制面板可见，则隐藏它
        /// 4. 如果形状绘制面板不可见，则显示它
        /// </remarks>
        internal void ImageDrawShape_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("打开几何工具")) return;

            if (AnimationsHelper.IsPopupTargetingOpen(BorderDrawShape)
                || AnimationsHelper.IsPopupTargetingOpen(BoardBorderDrawShape))
            {
                AnimationsHelper.HidePopupWithSlideAndFade(BorderDrawShape);
                AnimationsHelper.HidePopupWithSlideAndFade(BoardBorderDrawShape);
                OnShapeDrawPopupClosed();
                LogHelper.WriteLogToFile("[Shape] 几何工具面板已关闭", LogHelper.LogType.Info);
                return;
            }

            // 菜单本身可能先切到批注；返回值必须在 PenIcon_Click 前抓取。
            if (drawingShapeMode == 0 && !isLongPressSelected)
                ResetShapeToolButtonFeedback();
            CaptureShapeToolReturnStateIfNeeded();
            if (!IsAnnotating)
            {
                PenIcon_Click(sender, e);
            }

            LogHelper.WriteLogToFile($"[Shape] 几何工具面板已打开 (mode={currentMode})", LogHelper.LogType.Info);
            DisarmCloseShapeMenuAfterLongPressLift();
            CancelScheduledShapeMenuClose();
            _longPressJustCompletedSender = null;
            HideSubPanels();
            if (Settings.Canvas.ShapeButtonClickEntersShapeMode
                && drawingShapeMode == 0
                && !isLongPressSelected)
                BeginPendingShapeMenuMode();

            if (currentMode == 0)
            {
                // 如果几何按钮不在浮动栏中，PlacementTarget 可能为 null，
                // 回退到工具按钮作为定位目标
                if (BorderDrawShape.PlacementTarget == null ||
                    !IsPlacementTargetVisible(BorderDrawShape.PlacementTarget))
                {
                    BorderDrawShape.PlacementTarget = ToolsFloatingBarBtn ?? ShapeDrawFloatingBarBtn;
                }
                // 同步几何选项开关状态
                if (ShapeDrawPopupContent?.AutoSelectDrawnShapeToggle != null)
                    ShapeDrawPopupContent.AutoSelectDrawnShapeToggle.IsOn = Settings.Canvas.AutoSelectDrawnShape;
                if (ShapeDrawPopupContent?.ShowCircleCenterToggle != null)
                    ShapeDrawPopupContent.ShowCircleCenterToggle.IsOn = Settings.Canvas.ShowCircleCenter;
                AnimationsHelper.ShowPopupWithSlideAndFade(BorderDrawShape);
                _popupManager?.BringToFront(BorderDrawShape);
            }
            else
            {
                // 白板模式：如果几何按钮不在白板工具栏中，回退到白板工具按钮
                if (BoardBorderDrawShape.PlacementTarget == null ||
                    !IsPlacementTargetVisible(BoardBorderDrawShape.PlacementTarget))
                {
                    var boardToolsBtn = FindView("board.tools");
                    if (boardToolsBtn != null)
                        BoardBorderDrawShape.PlacementTarget = boardToolsBtn;
                }
                // 同步几何选项开关状态
                if (BoardShapeDrawPopupContent?.AutoSelectDrawnShapeToggle != null)
                    BoardShapeDrawPopupContent.AutoSelectDrawnShapeToggle.IsOn = Settings.Canvas.AutoSelectDrawnShape;
                if (BoardShapeDrawPopupContent?.ShowCircleCenterToggle != null)
                    BoardShapeDrawPopupContent.ShowCircleCenterToggle.IsOn = Settings.Canvas.ShowCircleCenter;
                AnimationsHelper.ShowPopupWithSlideAndFade(BoardBorderDrawShape);
                _popupManager?.BringToFront(BoardBorderDrawShape);
            }
        }

        #endregion Floating Bar Control

        /// <summary>
        /// 检查 Popup 的 PlacementTarget 是否在可视树中且可见
        /// </summary>
        private bool IsPlacementTargetVisible(UIElement target)
        {
            if (target == null) return false;
            // 检查元素是否连接到实际的渲染窗口（PresentationSource）
            if (PresentationSource.FromVisual(target) == null) return false;
            if (target is FrameworkElement fe)
            {
                // 检查元素是否可见
                if (fe.Visibility != Visibility.Visible) return false;
                // 检查元素是否在屏幕上有实际尺寸
                if (fe.ActualWidth <= 0 && fe.ActualHeight <= 0) return false;
            }
            return true;
        }

        /// <summary>
        /// 形状绘制模式
        /// </summary>
        /// <remarks>
        /// 不同的值表示不同的形状绘制模式：
        /// 1: 直线
        /// 2: 箭头
        /// 3: 矩形
        /// 4: 椭圆
        /// 5: 圆形
        /// 6: 圆柱
        /// 7: 圆锥
        /// 8: 虚线
        /// 9: 长方体
        /// 10: 虚线圆形
        /// 11: 坐标系1
        /// 12: 坐标系2
        /// 13: 坐标系3
        /// 14: 坐标系4
        /// 15: 平行线
        /// 16: 中心椭圆
        /// 17: 坐标系5
        /// 18: 点线
        /// 19: 中心矩形
        /// 20: 抛物线1
        /// 21: 抛物线2
        /// 22: 带焦点的抛物线
        /// 23: 带焦点的中心椭圆
        /// 24: 双曲线
        /// 25: 带焦点的双曲线
        /// </remarks>
        private int drawingShapeMode;

        /// <summary>
        /// 用于存储是否是"选中"状态，便于后期抬笔后不做切换到笔的处理
        /// </summary>
        private bool isLongPressSelected;
        private UIElement _shapeToolButtonFeedbackElement;
        private int _activeShapeStylusId = -1;
        private bool _invokingSyntheticShapeMouseUp;
        private bool _pendingCloseShapeMenuAfterLongPress;
        private object _longPressActivatedShapeSender;
        private object _longPressJustCompletedSender;
        private bool _longPressReleaseHookInstalled;
        private int _shapeMenuCloseGeneration;

        private sealed class ShapeToolRestoreState
        {
            public string ToolMode;
            public InkCanvasEditingMode EditingMode;
            public bool ForceEraser;
            public bool ForcePointEraser;
        }

        private ShapeToolRestoreState _shapeToolRestoreState;
        private bool _shapeMenuPending;
        private bool _shapeMenuSelectionCommitted;
        private bool _restoringShapeToolState;

        /// <summary>
        /// 多指书写模式下，每根手指独立绘制单步几何图形的会话。
        /// 多步图形（长方体/双曲线）仍保持单指语义，不走这里。
        /// </summary>
        private sealed class ShapeDrawSession
        {
            public int TouchId;
            public Point IniP;
            public Stroke LastTempStroke;
            public StrokeCollection LastTempStrokes;
            public GeometryConstructionDescriptor PendingGeometryDescriptor;
        }

        private readonly Dictionary<int, ShapeDrawSession> _shapeDrawSessions = new();

        /// <summary>
        /// 手势设置为多指书写时，几何工具允许每根手指各画一个图形。
        /// 双指手势开启时仍由画布手势接管（两个手指移动/缩放/旋转画布）。
        /// </summary>
        private bool CanDrawShapesWithMultipleTouches()
            => MultiTouchWritingEnabled && drawingShapeMode != 0 && !isSingleFingerDragMode
               && !_isVideoPresenterSpecialMode
               && drawingShapeMode != 9 && drawingShapeMode != 24 && drawingShapeMode != 25;

        private void LoadShapeDrawSession(ShapeDrawSession session)
        {
            iniP = session.IniP;
            lastTempStroke = session.LastTempStroke;
            lastTempStrokeCollection = session.LastTempStrokes;
            _pendingGeometryConstructionDescriptor = session.PendingGeometryDescriptor;
        }

        private void SaveShapeDrawSession(ShapeDrawSession session)
        {
            session.IniP = iniP;
            session.LastTempStroke = lastTempStroke;
            session.LastTempStrokes = lastTempStrokeCollection;
            session.PendingGeometryDescriptor = _pendingGeometryConstructionDescriptor?.Clone();
        }

        private void CancelShapeDrawSessions()
        {
            _shapeDrawSessions?.Clear();
            _pendingGeometryConstructionDescriptor = null;
            isTouchDown = false;
            _activeShapeStylusId = -1;
            // 中止后必须解除“等下一次按下”的抑制，否则重新进入几何工具时第一笔移动会被吞掉。
            isWaitUntilNextTouchDown = false;
            _lastRawShapeEndP = null;
        }

        private void CaptureShapeToolReturnStateIfNeeded()
        {
            if (_shapeToolRestoreState != null || drawingShapeMode != 0) return;

            string mode = _currentToolMode;
            if (string.IsNullOrWhiteSpace(mode) || mode == "shape")
                mode = GetCurrentSelectedMode();
            if (string.Equals(mode, "shape", StringComparison.OrdinalIgnoreCase))
                mode = "pen";

            _shapeToolRestoreState = new ShapeToolRestoreState
            {
                ToolMode = string.IsNullOrWhiteSpace(mode) ? "pen" : mode,
                EditingMode = inkCanvas.EditingMode,
                ForceEraser = forceEraser,
                ForcePointEraser = forcePointEraser
            };
        }

        private void BeginPendingShapeMenuMode()
        {
            CaptureShapeToolReturnStateIfNeeded();
            _shapeMenuPending = true;
            _shapeMenuSelectionCommitted = false;
            drawingShapeMode = 0;
            isLongPressSelected = false;
            forceEraser = true;
            forcePointEraser = false;
            // 从橡皮擦打开几何菜单且配置了“点几何即切几何模式”时，必须立刻撤掉全屏 #01000000
            // 橡皮覆盖层与残留触点，否则覆盖层会在 EditingMode=None 下持续吞掉所有点击与书写。
            DisableEraserOverlay();
            ResetCanvasGestureInput(restoreMode: false);
            dec.Clear();
            isWaitUntilNextTouchDown = false;
            isTouchDown = false;
            isMouseDown = false;
            SetCurrentToolMode(InkCanvasEditingMode.None);
            UpdateCurrentToolMode("shape");
        }

        private void ActivateShapeDrawingMode(int mode, bool pinned)
            => ActivateShapeDrawingMode(mode, pinned, closeMenu: true);

        private void ActivateShapeDrawingMode(int mode, bool pinned, bool closeMenu)
        {
            if (mode <= 0) return;
            if (mode == 26) ClearAllSelection();

            ResetShapeToolButtonFeedback();
            CaptureShapeToolReturnStateIfNeeded();
            _shapeMenuPending = false;
            _shapeMenuSelectionCommitted = true;
            drawingShapeMode = mode;
            forcePointEraser = false;
            DisableEraserOverlay();
            ResetCanvasGestureInput(restoreMode: false);
            dec.Clear();
            isWaitUntilNextTouchDown = false;
            isTouchDown = false;
            isMouseDown = false;
            _activeShapeStylusId = -1;
            lastTempStroke = null;
            lastTempStrokeCollection = null;
            _lastRawShapeEndP = null;
            isFirstTouchCuboid = true;
            CuboidStrokeCollection = null;
            CuboidFrontRectIniP = new Point();
            CuboidFrontRectEndP = new Point();
            drawMultiStepShapeCurrentStep = 0;
            drawMultiStepShapeSpecialStrokeCollection = null;
            forceEraser = true;
            GridInkCanvasSelectionCover.Visibility = Visibility.Collapsed;
            if (isSingleFingerDragMode) ToggleFingerDragMode(null, null);
            if (closeMenu)
                ReleaseShapePopupPointerCaptures();

            // drawingShapeMode 必须先落值：SetCurrentToolMode 内部会同步 WinRT，
            // 让 InkPresenter 在进入 shape 工具前停止接收 Pointer。
            SetCurrentToolMode(InkCanvasEditingMode.None);
            inkCanvas.IsManipulationEnabled = true;
            UpdateCurrentToolMode("shape");
            isLongPressSelected = pinned;
            if (closeMenu)
                DrawShapePromptToPen();
            else
                HideSubPanels("shape", autoAlignCenter: false, hidePopups: false);
        }

        private void CancelScheduledShapeMenuClose()
        {
            unchecked { _shapeMenuCloseGeneration++; }
        }

        private void ScheduleCloseShapeMenuAfterInput()
        {
            int gen = unchecked(++_shapeMenuCloseGeneration);
            void CloseNow()
            {
                if (gen != _shapeMenuCloseGeneration) return;
                _longPressJustCompletedSender = null;
                if (drawingShapeMode == 0) return;
                if (BorderDrawShape?.IsOpen == true || BoardBorderDrawShape?.IsOpen == true)
                    DrawShapePromptToPen();
            }

            if (Dispatcher != null && !Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                _ = Dispatcher.BeginInvoke(new Action(CloseNow), DispatcherPriority.Input);
            else
                CloseNow();
        }

        private void ArmCloseShapeMenuAfterLongPressLift(object sender)
        {
            _pendingCloseShapeMenuAfterLongPress = true;
            _longPressActivatedShapeSender = sender;
            _longPressJustCompletedSender = null;
            if (!_longPressReleaseHookInstalled)
            {
                InputManager.Current.PostProcessInput += OnLongPressShapeReleasePostProcessInput;
                _longPressReleaseHookInstalled = true;
            }
        }

        private void DisarmCloseShapeMenuAfterLongPressLift()
        {
            _pendingCloseShapeMenuAfterLongPress = false;
            _longPressActivatedShapeSender = null;
            if (_longPressReleaseHookInstalled)
            {
                InputManager.Current.PostProcessInput -= OnLongPressShapeReleasePostProcessInput;
                _longPressReleaseHookInstalled = false;
            }
        }

        private void OnLongPressShapeReleasePostProcessInput(object sender, ProcessInputEventArgs e)
        {
            if (!_pendingCloseShapeMenuAfterLongPress)
            {
                DisarmCloseShapeMenuAfterLongPressLift();
                return;
            }

            var input = e?.StagingItem?.Input;
            if (input == null) return;

            bool isRelease =
                (input is TouchEventArgs te
                    && (te.RoutedEvent == UIElement.TouchUpEvent
                        || te.RoutedEvent == UIElement.PreviewTouchUpEvent))
                || (input is StylusEventArgs se
                    && (se.RoutedEvent == Stylus.StylusUpEvent
                        || se.RoutedEvent == Stylus.PreviewStylusUpEvent
                        || se.RoutedEvent == Stylus.StylusOutOfRangeEvent))
                || (input is MouseButtonEventArgs me
                    && me.ChangedButton == MouseButton.Left
                    && (me.RoutedEvent == Mouse.MouseUpEvent
                        || me.RoutedEvent == Mouse.PreviewMouseUpEvent
                        || me.RoutedEvent == UIElement.MouseLeftButtonUpEvent));

            if (!isRelease) return;

            var completedSender = _longPressActivatedShapeSender;
            DisarmCloseShapeMenuAfterLongPressLift();
            _longPressJustCompletedSender = completedSender;
            ResetShapeToolButtonFeedback();
            ScheduleCloseShapeMenuAfterInput();
        }

        private void ReleaseShapePopupPointerCaptures()
        {
            try
            {
                if (BorderDrawShape?.Child != null)
                    InputCaptureHelper.ReleaseOwnedCaptures(BorderDrawShape.Child);
                if (BoardBorderDrawShape?.Child != null)
                    InputCaptureHelper.ReleaseOwnedCaptures(BoardBorderDrawShape.Child);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        private void InvokeSyntheticShapeMouseUp()
        {
            var mouseArgs = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = MouseLeftButtonUpEvent,
                Source = inkCanvas
            };
            bool prev = _invokingSyntheticShapeMouseUp;
            _invokingSyntheticShapeMouseUp = true;
            try
            {
                inkCanvas_MouseUp(inkCanvas, mouseArgs);
            }
            finally
            {
                _invokingSyntheticShapeMouseUp = prev;
            }
        }

        private void ShowShapeToolButtonPressFeedback(UIElement element)
        {
            if (element == null) return;

            ResetShapeToolButtonFeedback();
            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 0.3;
            _shapeToolButtonFeedbackElement = element;
        }

        private void ResetShapeToolButtonFeedback()
        {
            var element = _shapeToolButtonFeedbackElement;
            _shapeToolButtonFeedbackElement = null;
            if (element == null) return;

            element.BeginAnimation(OpacityProperty, null);
            element.Opacity = 1;
        }

        private void OnShapeDrawPopupClosed()
        {
            CancelPendingShapeLongPress();
            DisarmCloseShapeMenuAfterLongPressLift();
            CancelScheduledShapeMenuClose();
            _longPressJustCompletedSender = null;
            ResetShapeToolButtonFeedback();
            bool wasPending = _shapeMenuPending;
            bool wasCommitted = _shapeMenuSelectionCommitted;
            _shapeMenuPending = false;
            _shapeMenuSelectionCommitted = false;

            if (wasPending && !wasCommitted)
            {
                RestoreShapeToolReturnState();
            }
            else if (!wasCommitted && drawingShapeMode == 0 && !isLongPressSelected)
            {
                // 用户只是打开又关闭了菜单，没有选择图形。
                _shapeToolRestoreState = null;
            }
        }

        private void DiscardPendingShapeSelectionForToolChange()
        {
            if (_restoringShapeToolState) return;
            _shapeMenuPending = false;
            _shapeMenuSelectionCommitted = false;
            if (drawingShapeMode == 0 && !isLongPressSelected)
                _shapeToolRestoreState = null;
        }

        private void RestoreShapeToolReturnState()
        {
            DisarmCloseShapeMenuAfterLongPressLift();
            CancelScheduledShapeMenuClose();
            _longPressJustCompletedSender = null;
            var state = _shapeToolRestoreState;
            _shapeToolRestoreState = null;
            _shapeMenuPending = false;
            _shapeMenuSelectionCommitted = false;
            ResetShapeToolButtonFeedback();
            if ((_shapeDrawSessions?.Count ?? 0) > 0) CancelShapeDrawSessions();
            drawingShapeMode = 0;
            isLongPressSelected = false;
            lastTempStroke = null;
            lastTempStrokeCollection = null;
            _lastRawShapeEndP = null;

            if (state == null)
            {
                BtnPen_Click(null, null);
                UpdateCurrentToolMode("pen");
                return;
            }

            _restoringShapeToolState = true;
            try
            {
                forceEraser = state.ForceEraser;
                forcePointEraser = state.ForcePointEraser;
                if (string.Equals(state.ToolMode, "eraser", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(state.ToolMode, "eraserByStrokes", StringComparison.OrdinalIgnoreCase))
                {
                    EnableEraserOverlay();
                    ApplyAdvancedEraserShape();
                }
                else
                {
                    DisableEraserOverlay();
                }

                SetCurrentToolMode(state.EditingMode);
                UpdateCurrentToolMode(state.ToolMode);
            }
            finally
            {
                _restoringShapeToolState = false;
            }

            // UpdateCurrentToolMode 负责逻辑模式和浮动栏；板工具栏高亮需要再走一次同步。
            HideSubPanels(_currentToolMode, autoAlignCenter: false, hidePopups: false);
        }

        private void RestoreShapeToolAfterCompletedStroke()
        {
            if (!isLongPressSelected)
            {
                RestoreShapeToolReturnState();
                return;
            }

            // 固定模式下保持同一个图形工具，必须把双步/三步图形的临时步进状态复位，
            // 否则长方体、双曲线等第二次完成后再次绘制会沿用上一轮步骤。
            isFirstTouchCuboid = true;
            CuboidStrokeCollection = null;
            CuboidFrontRectIniP = new Point();
            CuboidFrontRectEndP = new Point();
            drawMultiStepShapeCurrentStep = 0;
            drawMultiStepShapeSpecialStrokeCollection = null;
        }

        private void AutoSelectCompletedShapeIfEnabled(StrokeCollection strokes)
        {
            if (!Settings.Canvas.AutoSelectDrawnShape || strokes == null || strokes.Count == 0 || inkCanvas == null)
                return;

            var selectableStrokes = new StrokeCollection();
            foreach (var stroke in strokes)
            {
                if (stroke != null && inkCanvas.Strokes.Contains(stroke) && !selectableStrokes.Contains(stroke))
                    selectableStrokes.Add(stroke);
            }

            if (selectableStrokes.Count == 0) return;

            if (drawingShapeMode == 0)
            {
                SetCurrentToolMode(InkCanvasEditingMode.Select);
                UpdateCurrentToolMode("select");
            }

            inkCanvas.Select(selectableStrokes);
        }

        /// <summary>收尾单根手指的几何图形并写入撤销记录。</summary>
        private bool TryCompleteMultiTouchShapeSession(int touchId)
        {
            if (!CanDrawShapesWithMultipleTouches()) return false;
            if (!_shapeDrawSessions.TryGetValue(touchId, out var session)) return false;

            _shapeDrawSessions.Remove(touchId);
            LoadShapeDrawSession(session);
            var completedMode = drawingShapeMode;
            StrokeCollection completedCollection = null;
            try
            {
                if (completedMode == 5 && lastTempStroke != null)
                {
                    var circle = new Circle(new Point(), 0, lastTempStroke);
                    circle.R = GetDistance(circle.Stroke.StylusPoints[0].ToPoint(),
                        circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].ToPoint()) / 2;
                    circle.Centroid = new Point(
                        (circle.Stroke.StylusPoints[0].X +
                         circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].X) / 2,
                        (circle.Stroke.StylusPoints[0].Y +
                         circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].Y) / 2);
                    circles.Add(circle);
                }

                // 每个会话只提交自己的笔画集合：_currentCommitType 是全局的，
                // 另一根手指收尾时不能影响本会话是否入历史。
                StrokeCollection collection = null;
                if (lastTempStrokeCollection != null && lastTempStrokeCollection.Count > 0)
                    collection = lastTempStrokeCollection;
                else if (lastTempStroke != null)
                    collection = new StrokeCollection { lastTempStroke };
                if (collection != null)
                {
                    _currentCommitType = CommitReason.UserInput;
                    if (completedMode == 26 && _pendingGeometryConstructionDescriptor != null)
                    {
                        var descriptor = _pendingGeometryConstructionDescriptor.Clone();
                        CommitDrawnShape(timeMachine, collection, 0);
                        CompleteGeometryConstructionCreation(collection, descriptor);
                        _pendingGeometryConstructionDescriptor = null;
                    }
                    else
                    {
                        CommitDrawnShape(timeMachine, collection, completedMode);
                        completedCollection = collection;
                    }
                    completedCollection = collection;
                }

                if (completedMode == 1 && lastTempStroke != null
                    && inkCanvas.Strokes.Contains(lastTempStroke))
                    PublishPluginCanvasLineCandidate(lastTempStroke, Plugins.CanvasLineSource.GeometryLine);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"多指几何收尾失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            finally
            {
                lastTempStroke = null;
                lastTempStrokeCollection = null;
                _lastRawShapeEndP = null;
                _currentCommitType = CommitReason.UserInput;
            }

            if (_shapeDrawSessions.Count == 0)
            {
                isTouchDown = false;
                isWaitUntilNextTouchDown = false;
                RestoreShapeToolAfterCompletedStroke();
            }
            if (completedMode != 26)
                AutoSelectCompletedShapeIfEnabled(completedCollection);
            return true;
        }

        #region Buttons

        /// <summary>
        /// 处理形状绘制面板固定按钮的鼠标抬起事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当形状绘制面板固定按钮被点击时：
        /// 1. 检查是否是当前按下的对象
        /// 2. 切换自动隐藏开关的状态
        /// 3. 根据开关状态更新图标为固定或未固定状态
        /// </remarks>
        private void SymbolIconPinBorderDrawShape_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (lastBorderMouseDownObject != sender) return;

            IsShapeBorderAutoHideEnabled = !IsShapeBorderAutoHideEnabled;

            if (sender is TextBlock glyph)
                glyph.Text = IsShapeBorderAutoHideEnabled ? FluentGlyphs.Pin : FluentGlyphs.Unpin;
        }

        /// <summary>
        /// 上一次鼠标按下的发送者
        /// </summary>
        private object lastMouseDownSender;
        private int _shapeLongPressToken;

        private void CancelPendingShapeLongPress()
        {
            unchecked { _shapeLongPressToken++; }
            lastMouseDownSender = null;
        }

        private void Image_MousePressCanceled(object sender, EventArgs e)
        {
            if (sender == null || ReferenceEquals(lastMouseDownSender, sender))
                CancelPendingShapeLongPress();
        }

        /// <summary>
        /// 上一次鼠标按下的时间
        /// </summary>
        private DateTime lastMouseDownTime = DateTime.MinValue;

        private int GetShapeDrawingModeForSender(object sender)
        {
            if (sender == null) return 0;
            if (TryGetParametricGeometryButton(sender, out var constructionKind, out int constructionVariant))
            {
                _activeGeometryConstructionKind = constructionKind;
                _activeGeometryConstructionVariant = constructionVariant;
                return 26;
            }
            if (sender == ImageDrawLine || sender == BoardImageDrawLine) return 1;
            if (sender == ImageDrawDashedLine || sender == BoardImageDrawDashedLine) return 8;
            if (sender == ImageDrawDotLine || sender == BoardImageDrawDotLine) return 18;
            if (sender == ImageDrawArrow || sender == BoardImageDrawArrow) return 2;
            if (sender == ImageDrawParallelLine || sender == BoardImageDrawParallelLine) return 15;
            if (sender == ImageDrawRectangleCenter || sender == BoardImageDrawRectangleCenter) return 19;
            if (sender == ImageDrawCircle || sender == BoardImageDrawCircle) return 5;
            if (sender == ImageDrawDashedCircle || sender == BoardImageDrawDashedCircle) return 10;
            if (sender == ImageDrawEllipseCenter || sender == BoardImageDrawEllipseCenter) return 16;
            if (sender == ImageDrawEllipseCenterWithFocalPoint
                || sender == BoardImageDrawEllipseCenterWithFocalPoint) return 23;
            if (sender == ImageDrawCuboid || sender == BoardImageDrawCuboid) return 9;
            if (sender == ImageDrawRectangle || sender == BoardImageDrawRectangle) return 3;
            if (sender == ImageDrawCylinder || sender == BoardImageDrawCylinder) return 6;
            if (sender == ImageDrawCone || sender == BoardImageDrawCone) return 7;
            if (sender == ImageDrawCoordinate1 || sender == BoardImageDrawCoordinate1) return 11;
            if (sender == ImageDrawCoordinate2 || sender == BoardImageDrawCoordinate2) return 12;
            if (sender == ImageDrawCoordinate3 || sender == BoardImageDrawCoordinate3) return 13;
            if (sender == ImageDrawCoordinate4 || sender == BoardImageDrawCoordinate4) return 14;
            if (sender == ImageDrawCoordinate5 || sender == BoardImageDrawCoordinate5) return 17;
            if (sender == ImageDrawHyperbola || sender == BoardImageDrawHyperbola) return 24;
            if (sender == ImageDrawHyperbolaWithFocalPoint
                || sender == BoardImageDrawHyperbolaWithFocalPoint) return 25;
            if (sender == ImageDrawParabola1 || sender == BoardImageDrawParabola1) return 20;
            if (sender == ImageDrawParabolaWithFocalPoint
                || sender == BoardImageDrawParabolaWithFocalPoint) return 22;
            if (sender == ImageDrawParabola2 || sender == BoardImageDrawParabola2) return 21;
            return 0;
        }

        private void ShapeButton_ButtonMouseUp(object sender, MouseButtonEventArgs e)
        {
            CancelPendingShapeLongPress();
            if (TryBlockFrozenPageMutation("绘制几何图形")) return;
            int mode = GetShapeDrawingModeForSender(sender);
            if (mode == 0) return;

            if ((_pendingCloseShapeMenuAfterLongPress && ReferenceEquals(_longPressActivatedShapeSender, sender))
                || ReferenceEquals(_longPressJustCompletedSender, sender))
            {
                DisarmCloseShapeMenuAfterLongPressLift();
                _longPressJustCompletedSender = null;
                ResetShapeToolButtonFeedback();
                if (sender is UIElement longPressUi)
                {
                    longPressUi.BeginAnimation(OpacityProperty, null);
                    longPressUi.Opacity = 1;
                }
                // 长按触发时已进入固定几何模式；抬手后放到下一 Input 帧收起菜单，
                // 让当前 TouchUp/StylusUp/MouseUp 在 PopupRoot 存活状态下完整结束。
                ScheduleCloseShapeMenuAfterInput();
                return;
            }

            DisarmCloseShapeMenuAfterLongPressLift();
            _longPressJustCompletedSender = null;
            bool pinned = isLongPressSelected
                || Settings.Canvas.ShapeButtonClickEntersShapeMode;
            ActivateShapeDrawingMode(mode, pinned, closeMenu: false);
            if (sender is UIElement ui)
            {
                ui.BeginAnimation(OpacityProperty, null);
                ui.Opacity = 1;
            }
            ScheduleCloseShapeMenuAfterInput();
        }

        /// <summary>
        /// 处理形状绘制按钮的鼠标按下事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当形状绘制按钮被长按（500毫秒）时：
        /// 1. 记录当前按下的对象和时间
        /// 2. 等待500毫秒检查是否仍然是同一个对象
        /// 3. 如果是同一个对象，设置透明度动画
        /// 4. 禁用橡皮擦覆盖
        /// 5. 设置强制橡皮擦模式
        /// 6. 根据不同的按钮设置不同的形状绘制模式
        /// 7. 更新工具模式缓存
        /// 8. 设置长按选中标志
        /// 9. 如果是单指拖拽模式，取消该模式
        /// </remarks>
        private async void Image_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (TryBlockFrozenPageMutation("绘制几何图形"))
            {
                e.Handled = true;
                return;
            }
            int token = unchecked(++_shapeLongPressToken);
            _longPressJustCompletedSender = null;
            lastMouseDownSender = sender;
            lastMouseDownTime = DateTime.Now;

            await Task.Delay(500);

            if (token != _shapeLongPressToken || !ReferenceEquals(lastMouseDownSender, sender))
                return;

            void TryTriggerLongPress()
            {
                if (token != _shapeLongPressToken || !ReferenceEquals(lastMouseDownSender, sender))
                    return;
                bool popupOpen = BorderDrawShape?.IsOpen == true || BoardBorderDrawShape?.IsOpen == true;
                if (!popupOpen)
                {
                    lastMouseDownSender = null;
                    return;
                }
                lastMouseDownSender = null;
                int mode = GetShapeDrawingModeForSender(sender);
                if (mode > 0)
                {
                    // 长按 500ms 命中时手指/笔仍按在 PopupRoot 上：绝不能此时销毁 Popup（IsOpen=false），
                    // 否则 WPF WispLogic 丢失 StylusUp/TouchUp 会遗留僵尸触点导致后续 10 次触摸失效。
                    // 先切入固定几何模式并把按钮变暗给出确认反馈，等用户抬手后再关闭菜单。
                    ActivateShapeDrawingMode(mode, pinned: true, closeMenu: false);
                    ShowShapeToolButtonPressFeedback(sender as UIElement);
                    ArmCloseShapeMenuAfterLongPressLift(sender);
                }
            }

            if (Dispatcher != null && !Dispatcher.CheckAccess())
            {
                if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
                    _ = Dispatcher.BeginInvoke(new Action(TryTriggerLongPress));
                return;
            }
            TryTriggerLongPress();
        }

        /// <summary>
        /// 处理画笔按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">路由事件参数</param>
        /// <remarks>
        /// 当画笔按钮被点击时：
        /// 1. 禁用强制橡皮擦模式
        /// 2. 重置形状绘制模式
        /// 3. 设置墨水画布编辑模式为墨迹
        /// 4. 启用墨水画布的操作功能
        /// 5. 取消单指拖拽模式
        /// 6. 重置长按选中标志
        /// </remarks>
        private void BtnPen_Click(object sender, RoutedEventArgs e)
        {
            if (TryBlockFrozenPageMutation("切换到画笔")) return;
            DisarmCloseShapeMenuAfterLongPressLift();
            CancelScheduledShapeMenuClose();
            _longPressJustCompletedSender = null;
            forceEraser = false;
            ResetShapeToolButtonFeedback();
            if ((_shapeDrawSessions?.Count ?? 0) > 0) CancelShapeDrawSessions();
            drawingShapeMode = 0;
            inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            isLongPressSelected = false;
        }

        /// <summary>
        /// 检查是否在多点触控模式下绘制形状
        /// </summary>
        /// <returns>返回一个表示操作成功的Task<bool></returns>
        /// <remarks>
        /// 检查多点触控模式并在需要时禁用：
        /// 1. 如果当前在多点触控模式下
        /// 2. 禁用多点触控模式
        /// 3. 记录之前的多点触控模式状态
        /// 4. 返回成功的任务
        /// </remarks>
        private Task<bool> CheckIsDrawingShapesInMultiTouchMode()
        {
            if (TryBlockFrozenPageMutation("绘制几何图形"))
                return Task.FromResult(false);

            // 多指书写模式不再强制关闭：几何工具已支持每根手指独立绘制一个图形。
            // 双指手势模式的开启/关闭由手势设置决定，与这里无关。
            return Task.FromResult(true);
        }

        /// <summary>
        /// 处理绘制直线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制直线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 如果是长按操作，设置绘制模式为直线
        /// 3. 重置鼠标按下发送者
        /// 4. 如果是长按选中状态，处理相关逻辑
        /// 5. 提示切换到画笔模式
        /// </remarks>
        public async void BtnDrawLine_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            if (lastMouseDownSender == sender)
            {
                forcePointEraser = false;
                DisableEraserOverlay();

                forceEraser = true;
                drawingShapeMode = 1;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = true;
                CancelSingleFingerDragMode();
            }

            lastMouseDownSender = null;
            if (isLongPressSelected)
            {
                if (IsShapeBorderAutoHideEnabled) CollapseBorderDrawShape();
                if (sender is UIElement ui)
                {
                    var dA = new DoubleAnimation(1, 1, new Duration(TimeSpan.FromMilliseconds(0)));
                    ui.BeginAnimation(OpacityProperty, dA);
                }
            }

            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制虚线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制虚线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 如果是长按操作，设置绘制模式为虚线
        /// 3. 重置鼠标按下发送者
        /// 4. 如果是长按选中状态，处理相关逻辑
        /// 5. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawDashedLine_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            if (lastMouseDownSender == sender)
            {
                forcePointEraser = false;
                DisableEraserOverlay();

                forceEraser = true;
                drawingShapeMode = 8;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = true;
                CancelSingleFingerDragMode();
            }

            lastMouseDownSender = null;
            if (isLongPressSelected)
            {
                if (IsShapeBorderAutoHideEnabled) CollapseBorderDrawShape();
                if (sender is UIElement ui)
                {
                    var dA = new DoubleAnimation(1, 1, new Duration(TimeSpan.FromMilliseconds(0)));
                    ui.BeginAnimation(OpacityProperty, dA);
                }
            }

            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制点线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制点线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 如果是长按操作，设置绘制模式为点线
        /// 3. 重置鼠标按下发送者
        /// 4. 如果是长按选中状态，处理相关逻辑
        /// 5. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawDotLine_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            if (lastMouseDownSender == sender)
            {
                forcePointEraser = false;
                DisableEraserOverlay();

                forceEraser = true;
                drawingShapeMode = 18;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = true;
                CancelSingleFingerDragMode();
            }

            lastMouseDownSender = null;
            if (isLongPressSelected)
            {
                if (IsShapeBorderAutoHideEnabled) CollapseBorderDrawShape();
                if (sender is UIElement ui)
                {
                    var dA = new DoubleAnimation(1, 1, new Duration(TimeSpan.FromMilliseconds(0)));
                    ui.BeginAnimation(OpacityProperty, dA);
                }
            }

            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制箭头按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制箭头按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 如果是长按操作，设置绘制模式为箭头
        /// 3. 重置鼠标按下发送者
        /// 4. 如果是长按选中状态，处理相关逻辑
        /// 5. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawArrow_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            if (lastMouseDownSender == sender)
            {
                forcePointEraser = false;
                DisableEraserOverlay();

                forceEraser = true;
                drawingShapeMode = 2;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = true;
                CancelSingleFingerDragMode();
            }

            lastMouseDownSender = null;
            if (isLongPressSelected)
            {
                if (IsShapeBorderAutoHideEnabled) CollapseBorderDrawShape();
                if (sender is UIElement ui)
                {
                    var dA = new DoubleAnimation(1, 1, new Duration(TimeSpan.FromMilliseconds(0)));
                    ui.BeginAnimation(OpacityProperty, dA);
                }
            }

            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制平行线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制平行线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 如果是长按操作，设置绘制模式为平行线
        /// 3. 重置鼠标按下发送者
        /// 4. 如果是长按选中状态，处理相关逻辑
        /// 5. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawParallelLine_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            if (lastMouseDownSender == sender)
            {
                forcePointEraser = false;
                DisableEraserOverlay();

                forceEraser = true;
                drawingShapeMode = 15;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = true;
                CancelSingleFingerDragMode();
            }

            lastMouseDownSender = null;
            if (isLongPressSelected)
            {
                if (IsShapeBorderAutoHideEnabled) CollapseBorderDrawShape();
                if (sender is UIElement ui)
                {
                    var dA = new DoubleAnimation(1, 1, new Duration(TimeSpan.FromMilliseconds(0)));
                    ui.BeginAnimation(OpacityProperty, dA);
                }
            }

            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制坐标系1按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制坐标系1按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为坐标系1
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCoordinate1_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 11;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制坐标系2按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制坐标系2按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为坐标系2
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCoordinate2_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 12;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制坐标系3按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制坐标系3按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为坐标系3
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCoordinate3_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 13;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制坐标系4按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制坐标系4按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为坐标系4
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCoordinate4_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 14;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制坐标系5按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制坐标系5按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为坐标系5
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCoordinate5_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 17;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制矩形按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制矩形按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为矩形
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawRectangle_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 3;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制中心矩形按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制中心矩形按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为中心矩形
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawRectangleCenter_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 19;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制椭圆按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制椭圆按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为椭圆
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawEllipse_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 4;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制圆形按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制圆形按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为圆形
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCircle_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 5;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制中心椭圆按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制中心椭圆按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为中心椭圆
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCenterEllipse_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 16;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制带焦点的中心椭圆按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制带焦点的中心椭圆按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为带焦点的中心椭圆
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCenterEllipseWithFocalPoint_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 23;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制虚线圆形按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制虚线圆形按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为虚线圆形
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawDashedCircle_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 10;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制双曲线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制双曲线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为双曲线
        /// 6. 重置多步形状绘制当前步骤
        /// 7. 设置墨水画布编辑模式为无
        /// 8. 启用墨水画布的操作功能
        /// 9. 取消单指拖拽模式
        /// 10. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawHyperbola_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 24;
            drawMultiStepShapeCurrentStep = 0;
            drawMultiStepShapeSpecialStrokeCollection = null;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制带焦点的双曲线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制带焦点的双曲线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为带焦点的双曲线
        /// 6. 重置多步形状绘制当前步骤
        /// 7. 设置墨水画布编辑模式为无
        /// 8. 启用墨水画布的操作功能
        /// 9. 取消单指拖拽模式
        /// 10. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawHyperbolaWithFocalPoint_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 25;
            drawMultiStepShapeCurrentStep = 0;
            drawMultiStepShapeSpecialStrokeCollection = null;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制抛物线1按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制抛物线1按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为抛物线1
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawParabola1_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 20;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制带焦点的抛物线按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制带焦点的抛物线按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为带焦点的抛物线
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawParabolaWithFocalPoint_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 22;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制抛物线2按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制抛物线2按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为抛物线2
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawParabola2_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 21;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制圆柱按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制圆柱按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为圆柱
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCylinder_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 6;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制圆锥按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制圆锥按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为圆锥
        /// 6. 设置墨水画布编辑模式为无
        /// 7. 启用墨水画布的操作功能
        /// 8. 取消单指拖拽模式
        /// 9. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCone_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 7;
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        /// <summary>
        /// 处理绘制长方体按钮点击事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当绘制长方体按钮被点击时：
        /// 1. 检查是否在多点触控模式下
        /// 2. 禁用点橡皮擦模式
        /// 3. 禁用橡皮擦覆盖
        /// 4. 设置强制橡皮擦模式
        /// 5. 设置绘制模式为长方体
        /// 6. 重置长方体绘制的首次触摸标志
        /// 7. 初始化长方体前方面矩形的起始点和结束点
        /// 8. 设置墨水画布编辑模式为无
        /// 9. 启用墨水画布的操作功能
        /// 10. 取消单指拖拽模式
        /// 11. 提示切换到画笔模式
        /// </remarks>
        private async void BtnDrawCuboid_Click(object sender, MouseButtonEventArgs e)
        {
            if (!await CheckIsDrawingShapesInMultiTouchMode()) return;
            forcePointEraser = false;
            DisableEraserOverlay();

            forceEraser = true;
            drawingShapeMode = 9;
            isFirstTouchCuboid = true;
            CuboidFrontRectIniP = new Point();
            CuboidFrontRectEndP = new Point();
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.IsManipulationEnabled = true;
            CancelSingleFingerDragMode();
            DrawShapePromptToPen();
        }

        #endregion

        /// <summary>
        /// 处理墨水画布的触摸移动事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">触摸事件参数</param>
        /// <remarks>
        /// 当在墨水画布上发生触摸移动时：
        /// 1. 如果是单指拖拽模式，直接返回
        /// 2. 如果是形状绘制模式：
        ///    - 如果等待下一次触摸按下，直接返回
        ///    - 如果触摸点数量大于1，设置等待标志并清理临时笔画
        ///    - 确保墨水画布编辑模式为无
        /// 3. 调用MouseTouchMove方法处理触摸点位置
        /// </remarks>
        private void inkCanvas_TouchMove(object sender, TouchEventArgs e)
        {
            if (IsWpfTouchSuppressedForRawInputStack(e, false)) return;

            if (IsBoardRoamingMode) return;

            // 视频展台特殊模式：触摸移动交给 VideoPresenterSpecialModeContainer 的 Manipulation 处理
            // 图形绘制模式例外：需要走正常绘制流程
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select) return;
            if (_isVideoPresenterSpecialMode && drawingShapeMode == 0) return;

            if (isSingleFingerDragMode) return;
            if (drawingShapeMode == 0) return;

            // 多指书写：每根手指只更新自己的图形，互不干扰。
            if (CanDrawShapesWithMultipleTouches())
            {
                if (!_shapeDrawSessions.TryGetValue(e.TouchDevice.Id, out var session)) return;
                if (inkCanvas.EditingMode != InkCanvasEditingMode.None)
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                LoadShapeDrawSession(session);
                MouseTouchMove(e.GetTouchPoint(inkCanvas).Position);
                SaveShapeDrawSession(session);
                return;
            }

            if (isWaitUntilNextTouchDown) return;
            // 仅允许真正从 inkCanvas.PreviewTouchDown 落笔的触点驱动几何图形绘制：
            // 长按几何菜单 500ms 固定选中后，菜单会在手指尚未抬起时自动收起；若手指继续贴屏移动，
            // 该触点从未触发 InkCanvas_PreviewTouchDown（isTouchDown=false 且不在 dec 中），
            // 必须忽略而不能拿陈旧 iniP / (0,0) 直接拉出残影或乱画整屏图形。
            if (!isTouchDown || !dec.Contains(e.TouchDevice.Id)) return;

            if (dec.Count > 1)
            {
                isWaitUntilNextTouchDown = true;
                try
                {
                    inkCanvas.Strokes.Remove(lastTempStroke);
                    inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                }
                catch
                {
                    Trace.WriteLine("lastTempStrokeCollection failed.");
                }

                return;
            }

            if (inkCanvas.EditingMode != InkCanvasEditingMode.None)
                inkCanvas.EditingMode = InkCanvasEditingMode.None;

            MouseTouchMove(e.GetTouchPoint(inkCanvas).Position);
        }

        /// <summary>
        /// 多笔完成的图形 当前所处在的笔画步骤
        /// </summary>
        private int drawMultiStepShapeCurrentStep;

        /// <summary>
        /// 多笔完成的图形 当前所处在的笔画集合
        /// </summary>
        private StrokeCollection drawMultiStepShapeSpecialStrokeCollection = new StrokeCollection();

        //double drawMultiStepShapeSpecialParameter1 = 0.0; //多笔完成的图形 特殊参数 通常用于表示a
        //double drawMultiStepShapeSpecialParameter2 = 0.0; //多笔完成的图形 特殊参数 通常用于表示b

        /// <summary>
        /// 多笔完成的图形 特殊参数 通常用于表示k
        /// </summary>
        private double drawMultiStepShapeSpecialParameter3;

        #region 形状绘制主函数

        /// <summary>
        /// 处理鼠标或触摸移动事件，用于形状绘制
        /// </summary>
        /// <param name="endP">结束点坐标</param>
        /// <remarks>
        /// 当鼠标或触摸在画布上移动时：
        /// 1. 禁用原有的FitToCurve，使用新的高级贝塞尔曲线平滑
        /// 2. 在绘制过程中禁用浮动栏交互，避免干扰绘制
        /// 3. 根据当前的绘制模式，生成不同的形状：
        ///    - 直线
        ///    - 虚线
        ///    - 点线
        ///    - 箭头
        ///    - 平行线
        ///    - 各种坐标系
        ///    - 矩形
        ///    - 中心矩形
        ///    - 椭圆
        ///    - 圆形
        ///    - 中心椭圆
        ///    - 带焦点的中心椭圆
        ///    - 虚线圆形
        ///    - 双曲线
        ///    - 带焦点的双曲线
        ///    - 抛物线
        ///    - 带焦点的抛物线
        ///    - 圆柱
        ///    - 圆锥
        ///    - 长方体
        /// 4. 移除之前的临时笔画，添加新生成的笔画
        /// </remarks>
        private Point? _lastRawShapeEndP;

        private static bool IsLineShapeMode(int shapeMode) =>
            shapeMode == 1 || shapeMode == 2 || shapeMode == 8 || shapeMode == 15 || shapeMode == 18;

        private static Point SnapLineEndPointIfShiftPressed(Point startPoint, Point endPoint, int shapeMode)
        {
            if (!IsLineShapeMode(shapeMode)) return endPoint;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != ModifierKeys.Shift) return endPoint;

            var dx = endPoint.X - startPoint.X;
            var dy = endPoint.Y - startPoint.Y;
            return Math.Abs(dx) >= Math.Abs(dy)
                ? new Point(endPoint.X, startPoint.Y)
                : new Point(startPoint.X, endPoint.Y);
        }

        private void RefreshLineShapeDrawingOnShiftToggle()
        {
            if ((isMouseDown || isTouchDown) && IsLineShapeMode(drawingShapeMode) && _lastRawShapeEndP.HasValue)
            {
                MouseTouchMove(_lastRawShapeEndP.Value);
            }
        }

        private void MouseTouchMove(Point endP)
        {
            _lastRawShapeEndP = endP;
            endP = SnapLineEndPointIfShiftPressed(iniP, endP, drawingShapeMode);
            // 绘制期间只禁用黑板回放层；浮动栏已迁到独立窗口，命中由浮窗自身处理
            BlackboardUIGridForInkReplay.IsHitTestVisible = false;
            Stroke stroke;
            var strokes = new StrokeCollection();
            switch (drawingShapeMode)
            {
                case 26:
                {
                    _currentCommitType = CommitReason.ShapeDrawing;
                    if (Keyboard.IsKeyDown(Key.LeftShift) || Keyboard.IsKeyDown(Key.RightShift))
                    {
                        Vector offset = endP - iniP;
                        if (offset.Length > 0.001)
                        {
                            double angle = Math.Atan2(offset.Y, offset.X);
                            double snap = Math.PI / 12;
                            angle = Math.Round(angle / snap) * snap;
                            endP = iniP + new Vector(Math.Cos(angle), Math.Sin(angle)) * offset.Length;
                        }
                    }
                    var descriptor = GeometryConstructionDescriptor.FromDrag(
                        _activeGeometryConstructionKind, iniP, endP, _activeGeometryConstructionVariant);
                    if (descriptor == null)
                    {
                        if (lastTempStrokeCollection != null)
                            inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                        lastTempStrokeCollection = null;
                        _pendingGeometryConstructionDescriptor = null;
                        return;
                    }

                    strokes = GeometryConstructionStroke.Build(descriptor, inkCanvas.DefaultDrawingAttributes);
                    if (strokes.Count == 0)
                    {
                        if (lastTempStrokeCollection != null)
                            inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                        lastTempStrokeCollection = null;
                        _pendingGeometryConstructionDescriptor = null;
                        return;
                    }

                    try { inkCanvas.Strokes.Remove(lastTempStrokeCollection); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStrokeCollection = strokes;
                    _pendingGeometryConstructionDescriptor = descriptor;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                }
                case 1:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    stroke = GenerateLineStroke(iniP, endP);
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStroke);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStroke = stroke;
                    inkCanvas.Strokes.Add(stroke);
                    break;
                case 8:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes.Add(GenerateDashedLineStrokeCollection(iniP, endP));
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 18:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes.Add(GenerateDotLineStrokeCollection(iniP, endP));
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 2:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    stroke = UInk.IccShapeDescriptor.Between(UInk.IccShapeDescriptor.Tool.Arrow, iniP, endP)
                        .Preview(inkCanvas.DefaultDrawingAttributes)[0];
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStroke);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStroke = stroke;
                    inkCanvas.Strokes.Add(stroke);
                    break;
                case 15:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes = UInk.IccShapeTools.Parallel(iniP, endP, inkCanvas.DefaultDrawingAttributes);
                    if (strokes.Count == 0) return;
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 11:
                case 12:
                case 13:
                case 14:
                case 17:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes = UInk.IccShapeTools.Axes(drawingShapeMode, iniP, endP, Settings.Canvas.ShowCoordinateUnitMarks,
                        inkCanvas.DefaultDrawingAttributes);
                    if (strokes.Count == 0) return;
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 3:
                case 19:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    stroke = UInk.IccShapeTools.Rectangle(iniP, endP, drawingShapeMode == 19, inkCanvas.DefaultDrawingAttributes);
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStroke);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStroke = stroke;
                    inkCanvas.Strokes.Add(stroke);
                    break;
                case 4:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    stroke = GenerateEllipseStroke(iniP, endP);
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStroke);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStroke = stroke;
                    inkCanvas.Strokes.Add(stroke);
                    break;
                case 5:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    var R = GetDistance(iniP, endP);
                    stroke = GenerateEllipseStroke(new Point(iniP.X - R, iniP.Y - R),
                        new Point(iniP.X + R, iniP.Y + R));
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStroke);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStroke = stroke;
                    inkCanvas.Strokes.Add(stroke);

                    // 如果启用了圆心标记功能，则绘制圆心
                    if (Settings.Canvas.ShowCircleCenter)
                    {
                        DrawCircleCenter(iniP);
                    }
                    break;
                case 16:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    var halfA = endP.X - iniP.X;
                    var halfB = endP.Y - iniP.Y;
                    stroke = GenerateEllipseStroke(new Point(iniP.X - halfA, iniP.Y - halfB),
                        new Point(iniP.X + halfA, iniP.Y + halfB));
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStroke);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStroke = stroke;
                    inkCanvas.Strokes.Add(stroke);
                    break;
                case 23:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes = UInk.IccShapeTools.EllipseWithFoci(iniP, endP, inkCanvas.DefaultDrawingAttributes);
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 10:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    R = GetDistance(iniP, endP);
                    strokes = GenerateDashedLineEllipseStrokeCollection(new Point(iniP.X - R, iniP.Y - R),
                        new Point(iniP.X + R, iniP.Y + R));
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 24:
                case 25:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    //双曲线 x^2/a^2 - y^2/b^2 = 1
                    if (Math.Abs(iniP.X - endP.X) < 0.01 || Math.Abs(iniP.Y - endP.Y) < 0.01) return;
                    if (drawMultiStepShapeCurrentStep == 0)
                    {
                        //第一笔：画渐近线
                        var k = Math.Abs((endP.Y - iniP.Y) / (endP.X - iniP.X));
                        strokes = UInk.IccShapeTools.HyperbolaAsymptotes(iniP, endP, inkCanvas.DefaultDrawingAttributes);
                        drawMultiStepShapeSpecialParameter3 = k;
                        drawMultiStepShapeSpecialStrokeCollection = strokes;
                    }
                    else
                    {
                        try
                        {
                            strokes = UInk.IccShapeTools.HyperbolaPreview(drawingShapeMode, iniP, endP,
                                drawMultiStepShapeSpecialParameter3, drawMultiStepShapeSpecialStrokeCollection,
                                inkCanvas.DefaultDrawingAttributes);
                        }
                        catch
                        {
                            return;
                        }
                    }

                    if (lastTempStrokeCollection != null)
                    {
                        foreach (var tempStroke in lastTempStrokeCollection)
                        {
                            if (inkCanvas.Strokes.Contains(tempStroke)) inkCanvas.Strokes.Remove(tempStroke);
                        }
                    }

                    // 鼠标第一步收尾会清空 lastTempStrokeCollection，渐近线仍需先移除再加入预览。
                    if (drawMultiStepShapeSpecialStrokeCollection != null)
                    {
                        foreach (var asymptoteStroke in drawMultiStepShapeSpecialStrokeCollection)
                        {
                            if (inkCanvas.Strokes.Contains(asymptoteStroke)) inkCanvas.Strokes.Remove(asymptoteStroke);
                        }
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 20:
                case 21:
                case 22:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes = UInk.IccShapeTools.ParabolaPreview(drawingShapeMode, iniP, endP, inkCanvas.DefaultDrawingAttributes);
                    if (strokes.Count == 0) return;
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 6:
                case 7:
                    _currentCommitType = CommitReason.ShapeDrawing;
                    strokes = UInk.IccShapeTools.Solid(drawingShapeMode == 6, iniP, endP, inkCanvas.DefaultDrawingAttributes);
                    try
                    {
                        inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }

                    lastTempStrokeCollection = strokes;
                    inkCanvas.Strokes.Add(strokes);
                    break;
                case 9:
                    // 画长方体
                    _currentCommitType = CommitReason.ShapeDrawing;
                    if (isFirstTouchCuboid)
                    {
                        strokes = UInk.IccShapeTools.CuboidFront(iniP, endP, inkCanvas.DefaultDrawingAttributes);
                        try
                        {
                            inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                        }
                        catch
                        {
                            Trace.WriteLine("lastTempStrokeCollection failed.");
                        }

                        lastTempStrokeCollection = strokes;
                        inkCanvas.Strokes.Add(strokes);
                        CuboidFrontRectIniP = iniP;
                        CuboidFrontRectEndP = endP;
                    }
                    else
                    {
                        strokes = UInk.IccShapeTools.CuboidBack(CuboidFrontRectIniP, CuboidFrontRectEndP,
                            Math.Abs(CuboidFrontRectIniP.Y - endP.Y), inkCanvas.DefaultDrawingAttributes);
                        try
                        {
                            inkCanvas.Strokes.Remove(lastTempStrokeCollection);
                        }
                        catch
                        {
                            Trace.WriteLine("lastTempStrokeCollection failed.");
                        }

                        lastTempStrokeCollection = strokes;
                        inkCanvas.Strokes.Add(strokes);
                    }

                    break;
            }
        }

        #endregion

        /// <summary>
        /// 长方体绘制的首次触摸标志
        /// </summary>
        /// <remarks>
        /// 用于标识是否是长方体绘制的第一次触摸，第一次触摸绘制正面矩形，第二次触摸绘制深度
        /// </remarks>
        private bool isFirstTouchCuboid = true;

        /// <summary>
        /// 长方体正面矩形的起始点
        /// </summary>
        private Point CuboidFrontRectIniP;

        /// <summary>
        /// 长方体正面矩形的结束点
        /// </summary>
        private Point CuboidFrontRectEndP;

        /// <summary>
        /// 上一次的临时笔画
        /// </summary>
        /// <remarks>
        /// 用于存储当前正在绘制的临时笔画，在绘制过程中实时更新
        /// </remarks>
        private Stroke lastTempStroke;

        /// <summary>
        /// 上一次的临时笔画集合
        /// </summary>
        /// <remarks>
        /// 用于存储当前正在绘制的临时笔画集合，在绘制复杂形状时使用
        /// </remarks>
        private StrokeCollection lastTempStrokeCollection = new StrokeCollection();

        /// <summary>
        /// 是否等待下一次触摸按下
        /// </summary>
        /// <remarks>
        /// 当触摸点数量大于1时，设置此标志并清理临时笔画
        /// </remarks>
        private bool isWaitUntilNextTouchDown;

        // 添加节流机制，减少更新频率
        /// <summary>
        /// 上一次更新时间
        /// </summary>
        private DateTime lastUpdateTime = DateTime.MinValue;

        /// <summary>
        /// 更新节流时间（毫秒）
        /// </summary>
        /// <remarks>
        /// 约60fps的更新频率，用于限制UI更新频率，提高性能
        /// </remarks>
        private const int UpdateThrottleMs = 16;

        /// <summary>
        /// 安全地更新临时笔画，减少预览闪烁
        /// </summary>
        /// <param name="newStroke">新的临时笔画</param>
        private void UpdateTempStrokeSafely(Stroke newStroke)
        {
            // 节流机制：限制更新频率
            var now = DateTime.Now;
            if ((now - lastUpdateTime).TotalMilliseconds < UpdateThrottleMs)
            {
                return;
            }
            lastUpdateTime = now;

            try
            {
                // 使用Dispatcher.BeginInvoke确保UI更新在UI线程上执行
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        // 先添加新笔画，再删除旧笔画，减少视觉闪烁
                        inkCanvas.Strokes.Add(newStroke);

                        if (lastTempStroke != null && inkCanvas.Strokes.Contains(lastTempStroke))
                        {
                            inkCanvas.Strokes.Remove(lastTempStroke);
                        }

                        lastTempStroke = newStroke;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"UpdateTempStrokeSafely 失败: {ex.Message}");
                        // 如果更新失败，确保清理状态
                        if (lastTempStroke != null && inkCanvas.Strokes.Contains(lastTempStroke))
                        {
                            try { inkCanvas.Strokes.Remove(lastTempStroke); } catch (Exception innerEx) { System.Diagnostics.Debug.WriteLine(innerEx); }
                        }
                        lastTempStroke = newStroke;
                        try { inkCanvas.Strokes.Add(newStroke); } catch (Exception innerEx) { System.Diagnostics.Debug.WriteLine(innerEx); }
                    }
                }), DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"UpdateTempStrokeSafely Dispatcher 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 安全地更新临时笔画集合，减少预览闪烁
        /// </summary>
        /// <param name="newStrokeCollection">新的临时笔画集合</param>
        private void UpdateTempStrokeCollectionSafely(StrokeCollection newStrokeCollection)
        {
            // 节流机制：限制更新频率
            var now = DateTime.Now;
            if ((now - lastUpdateTime).TotalMilliseconds < UpdateThrottleMs)
            {
                return;
            }
            lastUpdateTime = now;

            try
            {
                // 使用Dispatcher.BeginInvoke确保UI更新在UI线程上执行
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        // 先添加新笔画集合，再删除旧笔画集合，减少视觉闪烁
                        inkCanvas.Strokes.Add(newStrokeCollection);

                        if (lastTempStrokeCollection != null && lastTempStrokeCollection.Count > 0)
                        {
                            foreach (var stroke in lastTempStrokeCollection)
                            {
                                if (inkCanvas.Strokes.Contains(stroke))
                                {
                                    inkCanvas.Strokes.Remove(stroke);
                                }
                            }
                        }

                        lastTempStrokeCollection = newStrokeCollection;
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"UpdateTempStrokeCollectionSafely 失败: {ex.Message}");
                        // 如果更新失败，确保清理状态
                        if (lastTempStrokeCollection != null && lastTempStrokeCollection.Count > 0)
                        {
                            foreach (var stroke in lastTempStrokeCollection)
                            {
                                try { inkCanvas.Strokes.Remove(stroke); } catch (Exception innerEx) { System.Diagnostics.Debug.WriteLine(innerEx); }
                            }
                        }
                        lastTempStrokeCollection = newStrokeCollection;
                        try { inkCanvas.Strokes.Add(newStrokeCollection); } catch (Exception innerEx) { System.Diagnostics.Debug.WriteLine(innerEx); }
                    }
                }), DispatcherPriority.Render);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"UpdateTempStrokeCollectionSafely Dispatcher 失败: {ex.Message}");
            }
        }

        /// <summary>
        /// 生成椭圆几何图形的点列表
        /// </summary>
        /// <param name="st">起始点坐标</param>
        /// <param name="ed">结束点坐标</param>
        /// <param name="isDrawTop">是否绘制上半部分</param>
        /// <param name="isDrawBottom">是否绘制下半部分</param>
        /// <returns>返回椭圆的点列表</returns>
        /// <remarks>
        /// 根据给定的起始点和结束点，生成椭圆的点列表：
        /// 1. 计算椭圆的半长轴和半短轴
        /// 2. 根据参数决定是否绘制上半部分和下半部分
        /// 3. 使用参数方程生成椭圆上的点
        /// </remarks>
        private Stroke GenerateEllipseStroke(Point st, Point ed, bool isDrawTop = true, bool isDrawBottom = true)
        {
            var kind = isDrawTop && isDrawBottom ? UInk.IccShapeDescriptor.Tool.Ellipse : UInk.IccShapeDescriptor.Tool.Arc;
            return UInk.IccShapeDescriptor.Between(kind, st, ed, (isDrawBottom ? 1 : 0) | (isDrawTop ? 2 : 0))
                .Preview(inkCanvas.DefaultDrawingAttributes)[0];
        }

        /// <summary>
        /// 生成虚线椭圆的笔画集合
        /// </summary>
        /// <param name="st">起始点坐标</param>
        /// <param name="ed">结束点坐标</param>
        /// <param name="isDrawTop">是否绘制上半部分</param>
        /// <param name="isDrawBottom">是否绘制下半部分</param>
        /// <returns>返回虚线椭圆的笔画集合</returns>
        /// <remarks>
        /// 根据给定的起始点和结束点，生成虚线椭圆的笔画集合：
        /// 1. 计算椭圆的半长轴和半短轴
        /// 2. 根据参数决定是否绘制上半部分和下半部分
        /// 3. 使用参数方程生成椭圆上的点，并将其分割为虚线段
        /// 4. 为每个虚线段创建一个笔画
        /// </remarks>
        private StrokeCollection GenerateDashedLineEllipseStrokeCollection(Point st, Point ed, bool isDrawTop = true,
            bool isDrawBottom = true)
        {
            return UInk.IccShapeDescriptor.Between(UInk.IccShapeDescriptor.Tool.DashedArc, st, ed, (isDrawBottom ? 1 : 0) | (isDrawTop ? 2 : 0)).Preview(inkCanvas.DefaultDrawingAttributes);
        }

        /// <summary>
        /// 生成直线笔画
        /// </summary>
        /// <param name="st">起始点坐标</param>
        /// <param name="ed">结束点坐标</param>
        /// <returns>返回直线笔画</returns>
        /// <remarks>
        /// 根据给定的起始点和结束点，生成直线笔画：
        /// 1. 创建包含起始点和结束点的点列表
        /// 2. 将点列表转换为StylusPointCollection
        /// 3. 创建并返回带有默认绘图属性的笔画
        /// </remarks>
        private Stroke GenerateLineStroke(Point st, Point ed)
        {
            return UInk.IccShapeDescriptor.Between(UInk.IccShapeDescriptor.Tool.Line, st, ed).Preview(inkCanvas.DefaultDrawingAttributes)[0];
        }

        /// <summary>
        /// 生成虚线笔画集合
        /// </summary>
        /// <param name="st">起始点坐标</param>
        /// <param name="ed">结束点坐标</param>
        /// <returns>返回虚线笔画集合</returns>
        /// <remarks>
        /// 根据给定的起始点和结束点，生成虚线笔画集合：
        /// 1. 计算两点之间的距离和方向
        /// 2. 按照指定的步长将直线分割为虚线段
        /// 3. 为每个虚线段创建一个笔画
        /// 4. 返回包含所有虚线段笔画的集合
        /// </remarks>
        private StrokeCollection GenerateDashedLineStrokeCollection(Point st, Point ed)
        {
            return UInk.IccShapeDescriptor.Between(UInk.IccShapeDescriptor.Tool.Dash, st, ed).Preview(inkCanvas.DefaultDrawingAttributes);
        }

        /// <summary>
        /// 生成点线笔画集合
        /// </summary>
        /// <param name="st">起始点坐标</param>
        /// <param name="ed">结束点坐标</param>
        /// <returns>返回点线笔画集合</returns>
        /// <remarks>
        /// 根据给定的起始点和结束点，生成点线笔画集合：
        /// 1. 计算两点之间的距离和方向
        /// 2. 按照指定的步长在直线上生成点
        /// 3. 为每个点创建一个笔画
        /// 4. 返回包含所有点笔画的集合
        /// </remarks>
        private StrokeCollection GenerateDotLineStrokeCollection(Point st, Point ed)
        {
            return UInk.IccShapeDescriptor.Between(UInk.IccShapeDescriptor.Tool.Dot, st, ed).Preview(inkCanvas.DefaultDrawingAttributes);
        }

        /// <summary>
        /// 鼠标按下状态标志
        /// </summary>
        /// <remarks>
        /// 用于标识鼠标是否处于按下状态，在绘制过程中使用
        /// </remarks>
        private bool isMouseDown;
        private bool _isMouseRealtimeInking;

        /// <summary>
        /// 触摸按下状态标志
        /// </summary>
        /// <remarks>
        /// 用于标识触摸是否处于按下状态，在绘制过程中使用
        /// </remarks>
        private bool isTouchDown;

        /// <summary>
        /// 处理墨水画布的鼠标按下事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当在墨水画布上按下鼠标时：
        /// 1. 捕获鼠标输入
        /// 2. 禁用浮动栏和黑板UI的命中测试，避免干扰绘制
        /// 3. 设置鼠标按下状态标志
        /// 4. 如果需要更新起始点，则更新起始点为当前鼠标位置
        /// </remarks>
        private void inkCanvas_MouseDown(object sender, MouseButtonEventArgs e)
        {
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select) return;
            if (e.ChangedButton == MouseButton.Left && inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
            {
                BeginSecAgentStrokeErase(e.GetPosition(inkCanvas));
                if (MoveSecAgentStrokeErase(e.GetPosition(inkCanvas)))
                {
                    e.Handled = true;
                    return;
                }
            }
            if (IsBoardRoamingMode)
            {
                if (e.ChangedButton == MouseButton.Left && e.StylusDevice == null
                    && _boardRoamingContactIds.Count == 0 && !_isBoardRoamingPointerDown
                    && !_isBoardRoamingMultiTouchSuppressed)
                {
                    inkCanvas.CaptureMouse();
                    BlackboardUIGridForInkReplay.IsHitTestVisible = false;
                    BeginBoardRoaming(e.GetPosition(inkCanvas));
                }
                e.Handled = true;
                return;
            }

            // 触摸/笔提升的合成鼠标事件已有专属 Touch/Stylus 路径：
            // 自由书写与几何图形模式都必须忽略提升鼠标事件，否则触摸绘制几何时会和
            // InkCanvas_PreviewTouchDown/Move/Up 重复触发两次，长按收起菜单未抬手时也会误改 isMouseDown。
            if (e.StylusDevice != null
                && (drawingShapeMode != 0
                    || (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                        && !IsBoardRoamingMode)))
            {
                return;
            }

            // 鼠标自由书写：启用实时笔锋（InkStyle==3）或实时激光笔时走实时墨迹收集路径
            if (e.ChangedButton == MouseButton.Left && e.StylusDevice == null
                && (ShouldUseCustomWpfWetInkForMouse() || ShouldUseManualLaserStrokeCollection())
                && drawingShapeMode == 0)
            {
                _isMouseRealtimeInking = true;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                var p = e.GetPosition(inkCanvas);
                CancelPauseStraightenTimer(MouseRealtimeStrokeId);
                InitializeRealtimeBrushTipStateFromPoint(MouseRealtimeStrokeId, p);
                var sv = GetStrokeVisual(MouseRealtimeStrokeId);
                RealtimeInkPerformanceMonitor.BeginStroke(sv, RealtimeInkInputKind.Mouse);
                if (sv.IsLaserStroke && ShouldUseWpfLaserSpringSmoothing())
                    BeginWpfLaserSpringStroke(sv, MouseRealtimeStrokeId, p);
                else
                {
                    if (!sv.IsLaserStroke && ShouldUseCustomWpfRealtimeSmoothing())
                        StartWpfCustomRealtimeModeler(MouseRealtimeStrokeId, p);
                    if (!TryAppendRealtimeVelocityBrushTipPoint(sv, MouseRealtimeStrokeId, p))
                        AppendDirectTouchPoint(sv, MouseRealtimeStrokeId, p, 0.5f);
                }
                RealtimeInkFrameScheduler.RequestRedraw(sv);
            }

            inkCanvas.CaptureMouse();
            BlackboardUIGridForInkReplay.IsHitTestVisible = false;

            isMouseDown = true;
            if (NeedUpdateIniP()) iniP = e.GetPosition(inkCanvas);
        }

        /// <summary>
        /// 处理墨水画布的鼠标移动事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标事件参数</param>
        /// <remarks>
        /// 当在墨水画布上移动鼠标时：
        /// 1. 如果鼠标处于按下状态，调用MouseTouchMove方法处理移动
        /// 2. 如果启用了光标显示，根据编辑模式设置光标
        /// </remarks>
        private void inkCanvas_MouseMove(object sender, MouseEventArgs e)
        {
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select) return;
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                && e.LeftButton == MouseButtonState.Pressed
                && MoveSecAgentStrokeErase(e.GetPosition(inkCanvas)))
            {
                e.Handled = true;
                return;
            }
            // 视频展台特殊模式：鼠标拖动摄像头预览画面
            if (_isBoothMouseDragging)
            {
                VideoPresenterSpecialMode_HandleMouseMove(e);
                e.Handled = true;
                return;
            }

            // 板漫游：鼠标拖动移动整个板内容
            if (IsBoardRoamingMode)
            {
                if (_isBoardRoamingPointerDown && e.StylusDevice == null && _boardRoamingContactIds.Count == 0
                    && !_isBoardRoamingPopupDrag)
                    MoveBoardRoaming(e.GetPosition(inkCanvas));
                e.Handled = true;
                return;
            }

            // 几何绘制模式下跳过触摸/笔提升的合成鼠标移动，避免每帧重复调用 MouseTouchMove。
            if (drawingShapeMode != 0 && e.StylusDevice != null)
            {
                return;
            }

            if (_isMouseRealtimeInking && isMouseDown)
            {
                var sv = GetStrokeVisual(MouseRealtimeStrokeId);
                var pos = e.GetPosition(inkCanvas);
                if (sv.IsLaserStroke && _rawModelers.ContainsKey(MouseRealtimeStrokeId))
                {
                    AppendWpfLaserSpringPoint(sv, MouseRealtimeStrokeId, pos);
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                    ResetPauseStraightenTimer(MouseRealtimeStrokeId);
                }
                else if (_rawModelers.ContainsKey(MouseRealtimeStrokeId))
                {
                    AppendWpfCustomSmoothedSample(
                        sv,
                        MouseRealtimeStrokeId,
                        pos,
                        0.5f,
                        Stopwatch.GetTimestamp(),
                        mouseInput: true);
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                    ResetPauseStraightenTimer(MouseRealtimeStrokeId);
                }
                else if (TryAppendRealtimeVelocityBrushTipPoint(sv, MouseRealtimeStrokeId, pos))
                {
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                    ResetPauseStraightenTimer(MouseRealtimeStrokeId);
                }
                else if (sv.IsLaserStroke)
                {
                    sv.Add(new StylusPoint(pos.X, pos.Y, 0.5f));
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                    ResetPauseStraightenTimer(MouseRealtimeStrokeId);
                }
                else if (ShouldUseCustomWpfWetInkForMouse())
                {
                    AppendDirectTouchPoint(sv, MouseRealtimeStrokeId, pos, 0.5f);
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                    ResetPauseStraightenTimer(MouseRealtimeStrokeId);
                }
                else
                {
                    _isMouseRealtimeInking = false;
                    MouseTouchMove(pos);
                }
            }
            else if (isMouseDown)
            {
                MouseTouchMove(e.GetPosition(inkCanvas));
            }

            SetCursorBasedOnEditingMode(inkCanvas);
        }

        /// <summary>
        /// 处理墨水画布的鼠标抬起事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 当在墨水画布上抬起鼠标时：
        /// 1. 释放鼠标捕获
        /// 2. 启用浮动栏和黑板UI的命中测试
        /// 3. 根据不同的绘制模式进行处理：
        ///    - 圆形模式：创建圆形对象并添加到圆形集合
        ///    - 长方体模式：处理长方体绘制的两个步骤
        ///    - 双曲线模式：处理多步绘制的步骤切换
        /// 4. 还原到笔模式（除特殊情况外）
        /// 5. 提交笔画历史记录
        /// 6. 清理临时笔画和状态
        /// 7. 恢复FitToCurve设置
        /// </remarks>
        private void inkCanvas_MouseUp(object sender, MouseButtonEventArgs e)
        {
            EndSecAgentStrokeErase();
            // 视频展台特殊模式：结束鼠标拖动
            if (_isBoothMouseDragging)
            {
                VideoPresenterSpecialMode_HandleMouseUp(e);
                e.Handled = true;
                return;
            }

            // 板漫游：结束拖动
            if (IsBoardRoamingMode)
            {
                if (_isBoardRoamingPointerDown && e.ChangedButton == MouseButton.Left && e.StylusDevice == null
                    && _boardRoamingContactIds.Count == 0 && !_isBoardRoamingPopupDrag)
                {
                    EndBoardRoaming();
                    inkCanvas.ReleaseMouseCapture();
                    ViewboxFloatingBar.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                }
                e.Handled = true;
                return;
            }

            var completedShapeMode = drawingShapeMode;

            // 几何绘制模式下：
            // 1) 触摸/笔提升出来的合成 MouseUp（e.StylusDevice != null）忽略，交由 TouchUp/StylusUp 统一收尾；
            // 2) 长按几何菜单收起后手指/鼠标仍未抬起、随后在画布上松开时，并未经历 inkCanvas_MouseDown
            //    （!_invokingSyntheticShapeMouseUp && !isMouseDown），绝不能误推进长方体/双曲线步骤或提交空图形。
            if (completedShapeMode != 0 && !_invokingSyntheticShapeMouseUp)
            {
                if (e?.StylusDevice != null || !isMouseDown)
                {
                    if (e?.StylusDevice == null)
                    {
                        inkCanvas.ReleaseMouseCapture();
                        if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
                        if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                    }
                    return;
                }
            }

            if (_isMouseRealtimeInking)
            {
                StrokeVisual sv = null;
                bool committed = false;
                try
                {
                    sv = GetStrokeVisual(MouseRealtimeStrokeId);
                    if (sv?.IsLaserStroke == true && _rawModelers.ContainsKey(MouseRealtimeStrokeId))
                        FinishWpfLaserSpringStroke(sv, MouseRealtimeStrokeId);
                    else if (_rawModelers.ContainsKey(MouseRealtimeStrokeId))
                        FinishWpfCustomRealtimeModeler(
                            sv,
                            MouseRealtimeStrokeId,
                            0.5f,
                            mouseInput: true);
                    RealtimeInkFrameScheduler.Flush(sv);
                    var stroke = sv?.Stroke;
                    if (stroke != null)
                    {
                        bool isHighlighter = stroke.DrawingAttributes.IsHighlighter
                            || stroke.DrawingAttributes.StylusTip == StylusTip.Rectangle;
                        if (!isHighlighter
                            && !stroke.ContainsPropertyData(Ink.WinRT.WinRTStrokeConverter.PauseStraightenedGuid)
                            && _realtimeBrushTipStates.TryGetValue(MouseRealtimeStrokeId, out var rtMouseState))
                        {
                            rtMouseState.WidthEstimator?.ApplyTerminalTipTaper(stroke);
                        }
                        if (!stroke.ContainsPropertyData(RealtimeVelocityBrushTipAppliedGuid))
                            stroke.AddPropertyData(RealtimeVelocityBrushTipAppliedGuid, true);
                        if (IsLaserFadeCommitStroke(stroke))
                        {
                            ProcessCommittedStroke(stroke);
                        }
                        else
                        {
                            _gpuInkHost?.BeginBatchUpdate();
                            try
                            {
                                inkCanvas.Strokes.Add(stroke);
                                inkCanvas_StrokeCollected(inkCanvas, new InkCanvasStrokeCollectedEventArgs(stroke));
                            }
                            finally
                            {
                                _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                            }
                        }
                        committed = true;
                    }
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                finally
                {
                    RealtimeInkFrameScheduler.Cancel(sv);
                    if (committed)
                        RetireVisualCanvasAfterCommit(MouseRealtimeStrokeId);
                    else
                        RemoveVisualCanvas(MouseRealtimeStrokeId);
                    StrokeVisualList.Remove(MouseRealtimeStrokeId);
                    SyncDirectCompositionLiveStrokes();
                    VisualCanvasList.Remove(MouseRealtimeStrokeId);
                    TouchDownPointsList.Remove(MouseRealtimeStrokeId);
                    CleanupRealtimeBrushTipState(MouseRealtimeStrokeId);
                    _rawModelers.Remove(MouseRealtimeStrokeId);
                    CancelPauseStraightenTimer(MouseRealtimeStrokeId);
                    RealtimeInkPerformanceMonitor.EndStroke(sv);
                    _isMouseRealtimeInking = false;
                }
            }

            HandleEraserOperationEnded();
            inkCanvas.ReleaseMouseCapture();
            ViewboxFloatingBar.IsHitTestVisible = true;
            BlackboardUIGridForInkReplay.IsHitTestVisible = true;

            int completedMode = drawingShapeMode;
            StrokeCollection completedShapeCollection = null;
            if (lastTempStrokeCollection != null && lastTempStrokeCollection.Count > 0)
                completedShapeCollection = lastTempStrokeCollection;
            else if (lastTempStroke != null)
                completedShapeCollection = new StrokeCollection { lastTempStroke };
            if (drawingShapeMode == 5)
            {
                if (lastTempStroke != null)
                {
                    var circle = new Circle(new Point(), 0, lastTempStroke);
                    circle.R = GetDistance(circle.Stroke.StylusPoints[0].ToPoint(),
                        circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].ToPoint()) / 2;
                    circle.Centroid = new Point(
                        (circle.Stroke.StylusPoints[0].X +
                         circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].X) / 2,
                        (circle.Stroke.StylusPoints[0].Y +
                         circle.Stroke.StylusPoints[circle.Stroke.StylusPoints.Count / 2].Y) / 2);
                    circles.Add(circle);
                }

                if (lastIsInMultiTouchMode)
                {
                    ToggleSwitchEnableMultiTouchMode.IsOn = true;
                    lastIsInMultiTouchMode = false;
                }
            }

            if (drawingShapeMode != 9 && drawingShapeMode != 0 && drawingShapeMode != 24 && drawingShapeMode != 25)
            {
                if (isLongPressSelected) { }
                else
                {
                    RestoreShapeToolAfterCompletedStroke();
                    if (lastIsInMultiTouchMode)
                    {
                        ToggleSwitchEnableMultiTouchMode.IsOn = true;
                        lastIsInMultiTouchMode = false;
                    }
                }
            }

            if (drawingShapeMode == 9)
            {
                StrokeCollection completedCuboidStrokes = null;
                if (isFirstTouchCuboid)
                {
                    if (CuboidStrokeCollection == null) CuboidStrokeCollection = new StrokeCollection();
                    isFirstTouchCuboid = false;
                    var newIniP = new Point(Math.Min(CuboidFrontRectIniP.X, CuboidFrontRectEndP.X),
                        Math.Min(CuboidFrontRectIniP.Y, CuboidFrontRectEndP.Y));
                    var newEndP = new Point(Math.Max(CuboidFrontRectIniP.X, CuboidFrontRectEndP.X),
                        Math.Max(CuboidFrontRectIniP.Y, CuboidFrontRectEndP.Y));
                    CuboidFrontRectIniP = newIniP;
                    CuboidFrontRectEndP = newEndP;
                    try
                    {
                        CuboidStrokeCollection.Add(lastTempStrokeCollection);
                    }
                    catch
                    {
                        Trace.WriteLine("lastTempStrokeCollection failed.");
                    }
                }
                else
                {
                    if (lastIsInMultiTouchMode)
                    {
                        ToggleSwitchEnableMultiTouchMode.IsOn = true;
                        lastIsInMultiTouchMode = false;
                    }

                    if (_currentCommitType == CommitReason.ShapeDrawing)
                    {
                        try
                        {
                            CuboidStrokeCollection.Add(lastTempStrokeCollection);
                        }
                        catch
                        {
                            Trace.WriteLine("lastTempStrokeCollection failed.");
                        }

                        _currentCommitType = CommitReason.UserInput;
                        completedCuboidStrokes = CuboidStrokeCollection;
                        CommitDrawnShape(timeMachine, CuboidStrokeCollection, completedMode);
                        CuboidStrokeCollection = null;
                    }
                    RestoreShapeToolAfterCompletedStroke();
                    AutoSelectCompletedShapeIfEnabled(completedCuboidStrokes);
                }
            }

            if (drawingShapeMode == 24 || drawingShapeMode == 25)
            {
                if (drawMultiStepShapeCurrentStep == 0)
                {
                    drawMultiStepShapeCurrentStep = 1;
                }
                else
                {
                    drawMultiStepShapeCurrentStep = 0;
                    var asymptoteStrokes = drawMultiStepShapeSpecialStrokeCollection;
                    drawMultiStepShapeSpecialStrokeCollection = null;
                    if (asymptoteStrokes != null && asymptoteStrokes.Count > 0)
                    {
                        switch (Settings.Canvas.HyperbolaAsymptoteOption)
                        {
                            case OptionalOperation.Yes:
                            case OptionalOperation.No:
                                ApplyAsymptoteOption(Settings.Canvas.HyperbolaAsymptoteOption, false,
                                    inkCanvas.Strokes, asymptoteStrokes, lastTempStrokeCollection);
                                break;
                            case OptionalOperation.Ask:
                                StrokeCollection pendingCollection = null;
                                if (_currentCommitType == CommitReason.ShapeDrawing)
                                {
                                    _currentCommitType = CommitReason.UserInput;
                                    if (lastTempStrokeCollection != null && lastTempStrokeCollection.Count > 0)
                                        pendingCollection = lastTempStrokeCollection;
                                    else if (lastTempStroke != null)
                                        pendingCollection = new StrokeCollection { lastTempStroke };
                                }

                                // 推迟到当前触摸/手写笔输入事件处理完结后再弹出模态框，避免触摸屏上弹窗按钮无响应。
                                Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
                                {
                                    bool remove = MessageBoxHelper.Show(this, Properties.CanvasStrings.Shape_RemoveAsymptote,
                                        "Ink Canvas", MessageBoxButton.YesNo) == MessageBoxResult.Yes;
                                    ApplyAsymptoteOption(OptionalOperation.Ask, remove, inkCanvas.Strokes,
                                        asymptoteStrokes, pendingCollection);

                                    if (pendingCollection != null && pendingCollection.Count > 0)
                                    {
                                        CommitDrawnShape(timeMachine, pendingCollection, completedMode);
                                        AutoSelectCompletedShapeIfEnabled(pendingCollection);
                                    }
                                }));
                                break;
                        }
                    }

                    RestoreShapeToolAfterCompletedStroke();
                    if (lastIsInMultiTouchMode)
                    {
                        ToggleSwitchEnableMultiTouchMode.IsOn = true;
                        lastIsInMultiTouchMode = false;
                    }
                }
            }

            isMouseDown = false;
            _lastRawShapeEndP = null;
            if (ReplacedStroke != null || AddedStroke != null)
            {
                timeMachine.CommitStrokeEraseHistory(ReplacedStroke, AddedStroke);
                AddedStroke = null;
                ReplacedStroke = null;
            }

            if (_currentCommitType == CommitReason.ShapeDrawing && drawingShapeMode != 9)
            {
                _currentCommitType = CommitReason.UserInput;
                StrokeCollection collection = null;
                if (lastTempStrokeCollection != null && lastTempStrokeCollection.Count > 0)
                    collection = lastTempStrokeCollection;
                else if (lastTempStroke != null) collection = new StrokeCollection { lastTempStroke };
                if (collection != null)
                {
                    if (completedShapeMode == 26 && _pendingGeometryConstructionDescriptor != null)
                    {
                        var descriptor = _pendingGeometryConstructionDescriptor.Clone();
                        CommitDrawnShape(timeMachine, collection, 0);
                        CompleteGeometryConstructionCreation(collection, descriptor);
                        _pendingGeometryConstructionDescriptor = null;
                    }
                    else
                    {
                        CommitDrawnShape(timeMachine, collection, completedMode);
                        AutoSelectCompletedShapeIfEnabled(collection);
                    }
                }
                else if (completedShapeCollection != null)
                {
                    // 临时几何工具恢复原工具时会清空 lastTempStroke*，但仍应选中本次图形。
                    AutoSelectCompletedShapeIfEnabled(completedShapeCollection);
                }
            }

            if (completedShapeMode == 1 && lastTempStroke != null &&
                inkCanvas.Strokes.Contains(lastTempStroke))
                PublishPluginCanvasLineCandidate(
                    lastTempStroke,
                    Plugins.CanvasLineSource.GeometryLine);

            lastTempStroke = null;
            lastTempStrokeCollection = null;

            if (StrokeManipulationHistory?.Count > 0)
            {
                timeMachine.CommitStrokeManipulationHistory(StrokeManipulationHistory);
                foreach (var item in StrokeManipulationHistory)
                {
                    StrokeInitialHistory[item.Key] = item.Value.Item2;
                }
                StrokeManipulationHistory = null;
            }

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

        internal static void CommitDrawnShape(TimeMachine machine, StrokeCollection strokes, int mode = 0)
        {
            // 延迟确认等路径可能已经切回普通笔，以生成时保存在笔迹上的样式为准。
            foreach (var stroke in strokes)
            {
                var style = stroke.DrawingAttributes;
                UInk.UInkConversion.SetLogicalPenKind(stroke, style.IsHighlighter || style.StylusTip == StylusTip.Rectangle);
            }
            if (mode != 0) UInk.IccShapeDescriptor.Commit(strokes, mode);
            machine.CommitStrokeUserInputHistory(strokes);
        }

        internal static void ApplyAsymptoteOption(OptionalOperation option, bool removeOnAsk, StrokeCollection canvas,
            StrokeCollection asymptoteStrokes, StrokeCollection commitCollection)
        {
            if (option != OptionalOperation.No && (option != OptionalOperation.Ask || !removeOnAsk)) return;
            foreach (var asymptoteStroke in new StrokeCollection(asymptoteStrokes))
            {
                if (canvas.Contains(asymptoteStroke)) canvas.Remove(asymptoteStroke);
                // 已移除的渐近线不应进入最终图形的撤销/重做记录。
                commitCollection?.Remove(asymptoteStroke);
            }
        }

        /// <summary>
        /// 检查是否需要更新起始点
        /// </summary>
        /// <returns>返回是否需要更新起始点</returns>
        /// <remarks>
        /// 检查当前绘制模式和步骤，判断是否需要更新起始点：
        /// 1. 对于双曲线模式（24和25），如果是第二笔（步骤1），则不更新起点
        /// 2. 其他情况都需要更新起点
        /// </remarks>
        private bool NeedUpdateIniP()
        {
            if (drawingShapeMode == 24 || drawingShapeMode == 25)
            {
                if (drawMultiStepShapeCurrentStep == 1)
                    return false; // 第二笔不更新起点
            }
            return true;
        }
        /// <summary>
        /// 绘制圆心标记
        /// </summary>
        /// <param name="centerPoint">圆心位置</param>
        internal static Stroke CircleCenter(Point centerPoint, DrawingAttributes da)
        {
            // 创建一个点作为圆心标记
            var centerSize = 0.5; // 圆心标记的大小

            // 创建一个小圆作为圆心标记
            var circlePoints = new List<Point>();
            for (double angle = 0; angle <= 2 * Math.PI; angle += 0.1)
            {
                circlePoints.Add(new Point(
                    centerPoint.X + centerSize * Math.Cos(angle),
                    centerPoint.Y + centerSize * Math.Sin(angle)
                ));
            }

            // 绘制圆心点
            var point = new StylusPointCollection(circlePoints);
            var stroke = new Stroke(point)
            {
                DrawingAttributes = da.Clone()
            };

            // 设置圆心点的样式
            stroke.DrawingAttributes.Width = 2.0;
            stroke.DrawingAttributes.Height = 2.0;

            return stroke;
        }

        private void DrawCircleCenter(Point centerPoint)
        {
            try
            {
                inkCanvas.Strokes.Add(CircleCenter(centerPoint, inkCanvas.DefaultDrawingAttributes));
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"绘制圆心标记失败: {ex.Message}");
            }
        }
        /// <summary>
        /// 处理主窗口的鼠标移动事件
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标事件参数</param>
        private void MainWindow_OnMouseMove(object sender, MouseEventArgs e)
        {
            // 物理笔的提升鼠标事件由 PreviewStylus 圆点状态机处理。
            if (e.StylusDevice != null
                && e.StylusDevice.TabletDevice?.Type != TabletDeviceType.Touch)
                return;

            // 真实鼠标重新移动时立即收回笔圆点，恢复系统指针或用户自定义鼠标皮肤。
            ClearActivePenDrawingCursor(restoreSystemCursor: false);
            SetCursorBasedOnEditingMode(inkCanvas);
        }
    }
}
