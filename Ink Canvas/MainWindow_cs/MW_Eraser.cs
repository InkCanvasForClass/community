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

        /// <summary>
        /// 一个正在擦除的指针（笔 / 鼠标 / 每根手指各一份）。
        /// 面积擦每个指针持有独立的增量命中器，线擦共用同一份待删除预览集合。
        /// </summary>
        private sealed class EraserPointerState
        {
            public long Key;
            public bool LineMode;
            public IncrementalStrokeHitTester HitTester;
            public Image Feedback;
            public bool UsesPrimaryFeedback;
            public Point LastPoint;
            public bool HasLastPoint;
        }

        private Dictionary<long, EraserPointerState> _activeErasers = new();
        // 线擦预览：已经把笔迹从画布上摘下，暂时画在半透明层里，抬手/手势接管时统一删除。
        private List<Stroke> _pendingLineEraseStrokes = new();
        private HashSet<Stroke> _pendingLineEraseSet = new();
        private List<DrawingVisual> _pendingLineEraseVisuals = new();
        private VisualCanvas _strokeErasePreviewLayer;

        private const long EraserKeyTouchBase = 1L << 32;
        private const long EraserKeyMouse = 2L << 32;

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
            _strokeErasePreviewLayer = StrokeErasePreviewLayer;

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

            // 绑定事件处理：笔/鼠标/触摸统一走按指针隔离的擦除状态，
            // 多指书写模式下每根手指可以同时各擦各的。
            canvas.StylusDown += EraserOverlay_StylusDown;
            canvas.StylusMove += EraserOverlay_StylusMove;
            canvas.StylusUp += EraserOverlay_StylusUp;
            canvas.TouchDown += EraserOverlay_TouchDown;
            canvas.TouchMove += EraserOverlay_TouchMove;
            canvas.TouchUp += EraserOverlay_TouchUp;
            canvas.MouseDown += EraserOverlay_MouseDown;
            canvas.MouseMove += EraserOverlay_MouseMove;
            canvas.MouseUp += EraserOverlay_MouseUp;
            canvas.LostTouchCapture += EraserOverlay_LostTouchCapture;
            canvas.LostStylusCapture += EraserOverlay_LostStylusCapture;
            canvas.LostMouseCapture += EraserOverlay_LostMouseCapture;

            // 设置橡皮擦样式
            UpdateEraserStyle();

            // 启动/恢复会话可能已经先进入擦除模式；Loaded 时再按当前真实模式
            // 校准一次，避免覆盖层保持 Collapsed 后输入落到 WPF 原生直接删除。
            SyncEraserOverlayForCurrentEditingMode();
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
            _secAgentEraseInitialStates.Clear();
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

        // ================= 多指针擦除（笔 / 鼠标 / 触摸） =================

        private bool CanUseOverlayEraserPointer()
        {
            if (inkCanvas == null || eraserOverlayCanvas == null) return false;
            if (isPalmEraserActive) return false;
            // 展台线擦保留原生触摸路径（覆盖层在展台下不启用），避免阻断展台双指手势。
            if (_isVideoPresenterSpecialMode && inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                return false;
            return inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke;
        }

        /// <summary>
        /// 兜底：橡皮模式下若触摸已落到 InkCanvas（覆盖层意外失活），仍由覆盖层接管，
        /// 避免 WPF 原生 EraseByStroke 抢先直接删除而绕过半透明预览。
        /// </summary>
        private bool TryTakeOverEraserTouchFromInkCanvas(TouchEventArgs e)
        {
            if (_isVideoPresenterSpecialMode || IsExternalAnnotationActive || IsCurrentPageFrozen)
                return false;
            if (isPalmEraserActive || inkCanvas == null || eraserOverlayCanvas == null) return false;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
                return false;

            SyncEraserOverlayForCurrentEditingMode();
            if (!eraserOverlayCanvas.IsHitTestVisible) return false;
            if (!eraserOverlayCanvas.CaptureTouch(e.TouchDevice)) return false;

            StartEraserPointer(EraserKeyTouchBase + e.TouchDevice.Id,
                e.GetTouchPoint(inkCanvas).Position, false);
            e.Handled = true;
            return true;
        }

        private void EraserOverlay_StylusDown(object sender, StylusDownEventArgs e)
        {
            // 触摸提升出来的 Stylus 事件由 Touch 事件处理，避免同一根手指启动两次擦除。
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            if (!CanUseOverlayEraserPointer()) return;

            // 笔尾始终按面积擦处理（与 MainWindow_StylusDown 的既有行为保持一致）。
            if (e.StylusDevice.Inverted && inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                inkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;

            eraserOverlayCanvas.CaptureStylus();
            StartEraserPointer(e.StylusDevice.Id, e.GetPosition(inkCanvas), e.StylusDevice.Inverted);
        }

        private void EraserOverlay_StylusMove(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            MoveEraserPointer(e.StylusDevice.Id, e.GetPosition(inkCanvas));
        }

        private void EraserOverlay_StylusUp(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            if (!_activeErasers.ContainsKey(e.StylusDevice.Id)) return;
            ReleaseOverlayPointerCapture(sender as UIElement, e.StylusDevice, null);
            EndEraserPointer(e.StylusDevice.Id);
        }

        /// <summary>触摸会同时提升出 Mouse 事件；有任何触摸擦除时忽略鼠标副本，避免一根手指擦两次。</summary>
        private bool HasActiveTouchEraser()
            => _activeErasers != null
               && _activeErasers.Keys.Any(key => key >= EraserKeyTouchBase && key < EraserKeyMouse);

        private void EraserOverlay_MouseDown(object sender, MouseButtonEventArgs e)
        {
            // 由笔/触摸提升出的鼠标事件交给 Stylus/Touch 路径，避免重复擦除。
            if (e.ChangedButton != MouseButton.Left || e.StylusDevice != null) return;
            if (HasActiveTouchEraser()) return;
            if (!CanUseOverlayEraserPointer()) return;
            eraserOverlayCanvas.CaptureMouse();
            StartEraserPointer(EraserKeyMouse, e.GetPosition(inkCanvas), false);
        }

        private void EraserOverlay_MouseMove(object sender, MouseEventArgs e)
        {
            if (e.StylusDevice != null || e.LeftButton != MouseButtonState.Pressed) return;
            if (HasActiveTouchEraser()) return;
            MoveEraserPointer(EraserKeyMouse, e.GetPosition(inkCanvas));
        }

        private void EraserOverlay_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton != MouseButton.Left || e.StylusDevice != null) return;
            if (!_activeErasers.ContainsKey(EraserKeyMouse)) return;
            ReleaseOverlayPointerCapture(sender as UIElement, null, null);
            EndEraserPointer(EraserKeyMouse);
        }

        private void EraserOverlay_TouchDown(object sender, TouchEventArgs e)
        {
            if (!CanUseOverlayEraserPointer()) return;

            // 双指手势优先：先进入画布手势跟踪，第二指按下时直接切手势并终止擦除。
            if (TrackCanvasGestureTouchDown(e))
            {
                CancelActiveEraserPointersForGesture();
                return;
            }
            if (TryStartCanvasGesture(e))
            {
                CancelActiveEraserPointersForGesture();
                return;
            }

            // 触摸会先提升出一次鼠标按下，若鼠标副本已经开擦，这里收回它。
            if (_activeErasers.ContainsKey(EraserKeyMouse))
            {
                EndEraserPointer(EraserKeyMouse);
                eraserOverlayCanvas.ReleaseMouseCapture();
            }

            var key = EraserKeyTouchBase + e.TouchDevice.Id;
            eraserOverlayCanvas.CaptureTouch(e.TouchDevice);
            StartEraserPointer(key, e.GetTouchPoint(inkCanvas).Position, false);
        }

        private void EraserOverlay_TouchMove(object sender, TouchEventArgs e)
        {
            if (TryHandleCanvasGestureTouchMove(e)) return;
            MoveEraserPointer(EraserKeyTouchBase + e.TouchDevice.Id, e.GetTouchPoint(inkCanvas).Position);
        }

        private void EraserOverlay_TouchUp(object sender, TouchEventArgs e)
        {
            if (TryHandleCanvasGestureTouchUp(e)) return;
            var key = EraserKeyTouchBase + e.TouchDevice.Id;
            if (!_activeErasers.ContainsKey(key)) return;
            ReleaseOverlayPointerCapture(sender as UIElement, null, e.TouchDevice);
            EndEraserPointer(key);
        }

        private void EraserOverlay_LostTouchCapture(object sender, TouchEventArgs e)
        {
            var key = EraserKeyTouchBase + e.TouchDevice.Id;
            if (_activeErasers.ContainsKey(key)) EndEraserPointer(key);
        }

        private void EraserOverlay_LostStylusCapture(object sender, StylusEventArgs e)
        {
            if (e.StylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch) return;
            if (_activeErasers.ContainsKey(e.StylusDevice.Id)) EndEraserPointer(e.StylusDevice.Id);
        }

        private void EraserOverlay_LostMouseCapture(object sender, MouseEventArgs e)
        {
            if (_activeErasers.ContainsKey(EraserKeyMouse)) EndEraserPointer(EraserKeyMouse);
        }

        private void ReleaseOverlayPointerCapture(UIElement element, StylusDevice stylusDevice, TouchDevice touchDevice)
        {
            if (element == null) return;
            try
            {
                if (touchDevice != null) element.ReleaseTouchCapture(touchDevice);
                else if (stylusDevice != null) element.ReleaseStylusCapture();
                else element.ReleaseMouseCapture();
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void StartEraserPointer(long key, Point point, bool forceAreaMode)
        {
            if (key < 0) return;
            if (TryBlockFrozenPageMutation("擦除冻结页面")) return;
            if (_activeErasers.ContainsKey(key))
            {
                MoveEraserPointer(key, point);
                return;
            }

            if (currentSelectedElement != null)
            {
                currentSelectedElement.ReleaseMouseCapture();
                UnselectElement(currentSelectedElement);
                currentSelectedElement = null;
            }
            if (_activeErasers.Count == 0)
                _secAgentEraseInitialStates?.Clear();

            var state = new EraserPointerState
            {
                Key = key,
                // 以画布当前真实模式为准：笔尾/手掌擦会临时改写或恢复模式，
                // 单独的 isUsingStrokesEraser 缓存可能滞后并让后续线擦走错分支。
                LineMode = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke && !forceAreaMode,
                LastPoint = point,
                HasLastPoint = true
            };
            _activeErasers[key] = state;

            if (state.LineMode)
            {
                EraseStrokesAlongSegment(point, point);
                return;
            }

            try
            {
                state.HitTester = inkCanvas.Strokes.GetIncrementalStrokeHitTester(CreateGeometryEraserShape());
                state.HitTester.StrokeHit += EraserGeometry_StrokeHit;
                state.HitTester.AddPoint(point);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            ShowEraserPointerFeedback(state, point);
        }

        private void MoveEraserPointer(long key, Point point)
        {
            if (!_activeErasers.TryGetValue(key, out var state)) return;
            if (TryBlockFrozenPageMutation("擦除冻结页面"))
            {
                EndEraserPointer(key);
                return;
            }

            EraseSecAgentSceneElementsAt(point);
            if (state.LineMode)
            {
                EraseStrokesAlongSegment(state.HasLastPoint ? state.LastPoint : point, point);
            }
            else
            {
                try { state.HitTester?.AddPoint(point); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                ShowEraserPointerFeedback(state, point);
            }

            state.LastPoint = point;
            state.HasLastPoint = true;
        }

        private void EndEraserPointer(long key)
        {
            if (!_activeErasers.TryGetValue(key, out var state)) return;
            _activeErasers.Remove(key);

            if (state.HitTester != null)
            {
                state.HitTester.StrokeHit -= EraserGeometry_StrokeHit;
                try { state.HitTester.EndHitTesting(); }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                state.HitTester = null;
            }
            RemoveEraserPointerFeedback(state);

            if (_activeErasers.Count == 0) FinishEraserPointerGesture();
        }

        private void FinishEraserPointerGesture()
        {
            EndSecAgentStrokeErase();
            CommitPendingSecAgentEraseHistory();
            CommitPendingGeometryEraseHistory();
            FinalizePendingLineErase();
            HandleEraserOperationEnded();
        }

        /// <summary>
        /// 双指手势接管画布时调用：结束所有指针擦除（线擦预览立即生效），
        /// 之后两指用于移动/缩放/旋转画布。
        /// </summary>
        internal void CancelActiveEraserPointersForGesture()
        {
            // 先清理擦除状态，再释放覆盖层捕获，保证 LostTouchCapture 不会重复收尾、
            // 也不会在手势开始时误启动橡皮擦自动切回计时器。
            EndAllEraserPointers();
            try { eraserOverlayCanvas?.ReleaseAllTouchCaptures(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>结束全部指针擦除；已划过的线擦预览在这里真正删除并合并撤销记录。</summary>
        private void EndAllEraserPointers()
        {
            if (_activeErasers == null) return;
            if (_activeErasers.Count == 0 && (_pendingLineEraseStrokes?.Count ?? 0) == 0) return;

            foreach (var state in _activeErasers.Values.ToArray())
            {
                if (state.HitTester != null)
                {
                    state.HitTester.StrokeHit -= EraserGeometry_StrokeHit;
                    try { state.HitTester.EndHitTesting(); }
                    catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    state.HitTester = null;
                }
                RemoveEraserPointerFeedback(state);
            }
            _activeErasers.Clear();
            EndSecAgentStrokeErase();
            CommitPendingSecAgentEraseHistory();
            CommitPendingGeometryEraseHistory();
            FinalizePendingLineErase();
        }

        private void ShowEraserPointerFeedback(EraserPointerState state, Point point)
        {
            if (eraserOverlayCanvas == null) return;

            double width = Math.Max(eraserWidth, 10);
            double height = isEraserCircleShape ? eraserWidth : eraserWidth * 56 / 38;

            var feedback = state.Feedback;
            if (feedback == null)
            {
                // 第一个指针复用原有的橡皮擦反馈图；其余手指各创建一份，
                // 保证多指同时擦除时每根手指都有位置提示。
                if (eraserFeedback != null && !_activeErasers.Values.Any(s => s.UsesPrimaryFeedback))
                {
                    feedback = eraserFeedback;
                    state.UsesPrimaryFeedback = true;
                }
                else if (eraserFeedback != null)
                {
                    feedback = new Image
                    {
                        Source = eraserFeedback.Source,
                        Width = width,
                        Height = height,
                        IsHitTestVisible = false
                    };
                    eraserOverlayCanvas.Children.Add(feedback);
                }
                else return;
                state.Feedback = feedback;
            }

            if (state.UsesPrimaryFeedback)
            {
                feedback.Width = width;
                feedback.Height = height;
                feedback.Visibility = Visibility.Visible;
                if (eraserFeedbackTranslateTransform != null)
                {
                    eraserFeedbackTranslateTransform.X = point.X - width / 2;
                    eraserFeedbackTranslateTransform.Y = point.Y - height / 2;
                }
            }
            else
            {
                feedback.Width = width;
                feedback.Height = height;
                System.Windows.Controls.Canvas.SetLeft(feedback, point.X - width / 2);
                System.Windows.Controls.Canvas.SetTop(feedback, point.Y - height / 2);
            }
        }

        private void RemoveEraserPointerFeedback(EraserPointerState state)
        {
            if (state.Feedback == null) return;
            if (state.UsesPrimaryFeedback)
            {
                state.Feedback.Visibility = Visibility.Collapsed;
            }
            else
            {
                eraserOverlayCanvas?.Children.Remove(state.Feedback);
            }
            state.Feedback = null;
            state.UsesPrimaryFeedback = false;
        }

        /// <summary>
        /// 线擦：沿移动轨迹采样命中整条笔迹，摘下画布放进半透明预览层，
        /// 等所有手指抬起后再统一删除并提交一条撤销记录。
        /// </summary>
        private void EraseStrokesAlongSegment(Point from, Point to)
        {
            var hits = new StrokeCollection();
            var delta = to - from;
            var steps = Math.Max(1, (int)Math.Ceiling(delta.Length / 4.0));
            for (int i = 1; i <= steps; i++)
            {
                var point = from + delta * ((double)i / steps);
                try
                {
                    foreach (Stroke stroke in inkCanvas.Strokes.HitTest(point, 1.0))
                        hits.Add(stroke);
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            }

            if (hits.Count > 0) MarkStrokesForLineErase(hits);
        }

        private void MarkStrokesForLineErase(StrokeCollection hits)
        {
            if (hits == null || hits.Count == 0) return;
            _pendingLineEraseSet ??= new HashSet<Stroke>();
            _pendingLineEraseStrokes ??= new List<Stroke>();
            _pendingLineEraseVisuals ??= new List<DrawingVisual>();

            var added = false;
            foreach (Stroke stroke in hits)
            {
                if (stroke == null || _pendingLineEraseSet.Contains(stroke)) continue;
                if (stroke.ContainsPropertyData(FrozenStrokePropertyGuid)) continue;

                var previousCommitType = _currentCommitType;
                _currentCommitType = CommitReason.CodeInput;
                try
                {
                    // 从画布摘下后 InkCanvas 不会再命中它；预览层负责半透明显示。
                    inkCanvas.Strokes.Remove(stroke);
                }
                finally
                {
                    _currentCommitType = previousCommitType;
                }
                if (inkCanvas.Strokes.Contains(stroke)) continue;

                _pendingLineEraseSet.Add(stroke);
                _pendingLineEraseStrokes.Add(stroke);
                var visual = new DrawingVisual();
                using (var dc = visual.RenderOpen())
                    stroke.Draw(dc);
                _pendingLineEraseVisuals.Add(visual);
                added = true;
            }

            if (!added || _strokeErasePreviewLayer == null) return;
            foreach (var visual in _pendingLineEraseVisuals)
                if (!_strokeErasePreviewLayer.Visuals.Contains(visual))
                    _strokeErasePreviewLayer.AddVisual(visual);
            _strokeErasePreviewLayer.Visibility = Visibility.Visible;
            SetLiveInkLayersOccludedByLinePreview(true);
        }

        /// <summary>抬手/手势接管后真正删除线擦预览，并合并成一条撤销记录。</summary>
        private void FinalizePendingLineErase()
        {
            if (_pendingLineEraseStrokes == null || _pendingLineEraseStrokes.Count == 0)
            {
                _pendingLineEraseSet?.Clear();
                ClearLineErasePreview();
                return;
            }

            var strokes = new StrokeCollection(_pendingLineEraseStrokes);
            _pendingLineEraseStrokes.Clear();
            _pendingLineEraseSet?.Clear();
            ClearLineErasePreview();

            timeMachine.CommitStrokeEraseHistory(strokes);
            MarkCurrentPageInkChanged();
        }

        private void ClearLineErasePreview()
        {
            _pendingLineEraseVisuals?.Clear();
            SetLiveInkLayersOccludedByLinePreview(false);
            if (_strokeErasePreviewLayer != null)
            {
                _strokeErasePreviewLayer.Clear();
                _strokeErasePreviewLayer.Visibility = Visibility.Collapsed;
            }
        }

        /// <summary>
        /// 普通手写笔迹可能经过实时墨迹层或多线程墨迹层（Z=900/901），
        /// 这些层若残留同位置的完整副本，会盖住或叠实半透明预览，使墨迹看起来直接消失。
        /// 线擦预览期间临时隐藏这两层，结束后恢复。
        /// </summary>
        private void SetLiveInkLayersOccludedByLinePreview(bool occluded)
        {
            var visibility = occluded ? Visibility.Collapsed : Visibility.Visible;
            if (RealtimeInkLayer != null) RealtimeInkLayer.Visibility = visibility;
            if (MultithreadedInkLayer != null) MultithreadedInkLayer.Visibility = visibility;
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
                    if (InvokeSceneHitTest(element, "HitTestLocalPoint", localPoint, 4d))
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
                        if (InvokeSceneHitTest(element, "HitTestLocalPoint", localPoint, 4d))
                            return true;
                        if (IsSecAgentSceneLocalBoundsHit(element, localPoint, 4d))
                        {
                            return true;
                        }
                        return false;
                    }

                    var localRect = inverse.TransformBounds(canvasRect);
                    if (InvokeSceneRectTest(element, "IntersectsLocalRect", localRect, 4d))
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

        private static bool InvokeSceneHitTest(FrameworkElement element, string methodName, Point point, double tolerance)
        {
            var method = element.GetType().GetMethod(methodName, new[] { typeof(Point), typeof(double) });
            return method?.Invoke(element, new object[] { point, tolerance }) is bool result && result;
        }

        private static bool InvokeSceneRectTest(FrameworkElement element, string methodName, Rect rectangle, double tolerance)
        {
            var method = element.GetType().GetMethod(methodName, new[] { typeof(Rect), typeof(double) });
            return method?.Invoke(element, new object[] { rectangle, tolerance }) is bool result && result;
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
            // 多指同时擦除时，另一个命中器可能已经改写了这条笔迹。
            if (args.HitStroke == null || !inkCanvas.Strokes.Contains(args.HitStroke)) return;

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
            if (IsExternalAnnotationActive) { DisableEraserOverlay(); return; }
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
        /// 在绕过 EditingModeChanged 的保护性恢复路径后，按最终编辑模式重新同步橡皮覆盖层。
        /// 线擦/面积擦必须由覆盖层接管，否则触摸会落到 WPF 原生线擦并绕过半透明预览。
        /// </summary>
        private void SyncEraserOverlayForCurrentEditingMode()
        {
            if (inkCanvas == null || eraserOverlayCanvas == null) return;

            bool shouldEnable = inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                    && !_isVideoPresenterSpecialMode);
            if (shouldEnable)
            {
                EnableEraserOverlay();
                return;
            }

            DisableEraserOverlay();
        }

        /// <summary>
        /// 禁用橡皮擦覆盖层
        /// </summary>
        public void DisableEraserOverlay()
        {
            // 切工具可能发生在指针抬起之前：先结束所有指针擦除，
            // 已划过的线擦预览在这里真正删除并写入撤销记录。
            EndAllEraserPointers();

            if (eraserOverlayCanvas != null)
            {
                InputCaptureHelper.ReleaseOwnedCaptures(eraserOverlayCanvas);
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
            var pendingSceneHistoryCount = _secAgentEraseInitialStates.Count;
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
