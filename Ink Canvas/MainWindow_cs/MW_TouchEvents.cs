using Ink_Canvas.Controls;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.Ink.Gpu;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        #region Multi-Touch

        /// <summary>
        /// 是否处于多点触控模式
        /// </summary>
        private bool isInMultiTouchMode;
        /// <summary>
        /// 存储触摸设备ID的列表
        /// </summary>
        private List<int> dec = new List<int>();
        /// <summary>
        /// 视频展台：自己维护的"当前按下的触点"集合。
        /// 不能用 e.Manipulators.Count() 作为"几根手指"的判据 —— 多指书写收笔后
        /// WPF 的操纵会话可能残留接触，导致之后单指触摸被报成 2 个 manipulator，
        /// 从而把"单指写字"误判成"双指平移/缩放"。
        /// 本集合在 PreviewTouchDown 无条件加入、PreviewTouchUp 无条件移除，成对可靠。
        /// </summary>
        private readonly HashSet<int> _boothDownTouchIds = new HashSet<int>();
        private readonly HashSet<VisualCanvas> _retiringVisualCanvases = new HashSet<VisualCanvas>();
        /// <summary>
        /// 是否处于单指拖动模式
        /// </summary>
        private bool isSingleFingerDragMode;
        /// <summary>
        /// 中心点坐标
        /// </summary>
        private Point centerPoint = new Point(0, 0);
        /// <summary>
        /// 上次的InkCanvas编辑模式
        /// </summary>
        private InkCanvasEditingMode lastInkCanvasEditingMode = InkCanvasEditingMode.Ink;
        /// <summary>
        /// 上次触摸按下的时间
        /// </summary>
        private DateTime lastTouchDownTime = DateTime.MinValue;
        /// <summary>
        /// 多点触控延迟时间（毫秒）
        /// </summary>
        private const double MULTI_TOUCH_DELAY_MS = 100;
        private bool isMultiTouchTimerActive;
        private bool isPalmEraserActive;
        private bool palmEraserWasEnabledBeforeMultiTouch;
        private InkCanvasEditingMode palmEraserPreviousEditingMode = InkCanvasEditingMode.Ink;
        private readonly Dictionary<int, RealtimeBrushTipState> _realtimeBrushTipStates = new Dictionary<int, RealtimeBrushTipState>();
        private static readonly Guid RealtimeVelocityBrushTipAppliedGuid = new Guid("74E57D95-945F-4A8C-B52A-7D3EF2D4FD5B");
        internal const int MouseRealtimeStrokeId = -100001;
        private readonly HashSet<int> _activeRealtimeTouchStrokeIds = new HashSet<int>();
        private readonly HashSet<int> _activeRealtimeStylusStrokeIds = new HashSet<int>();
        private readonly HashSet<int> _activeTouchStrokeIds = new HashSet<int>();
        private bool _isInkCanvasManipulationEnabledBeforeTouchInk;
        private bool _hasStoredInkCanvasManipulationStateForTouchInk;
        private DateTime _boothLastStrokeEndTime = DateTime.MinValue;

        private readonly Dictionary<int, DispatcherTimer> _pauseStraightenTimers = new Dictionary<int, DispatcherTimer>();
        private const int PauseStraightenDelayMs = 300;

        private sealed class OneEuroFilter
        {
            private readonly float _minCutoff;
            private readonly float _beta;
            private readonly float _dCutoff;
            private bool _initialized;
            private float _xPrev;
            private float _dxPrev;

            public OneEuroFilter(float minCutoff, float beta, float dCutoff)
            {
                _minCutoff = minCutoff;
                _beta = beta;
                _dCutoff = dCutoff;
            }

            public float Filter(float value, float dt, float speed)
            {
                if (!_initialized)
                {
                    _initialized = true;
                    _xPrev = value;
                    _dxPrev = 0f;
                    return value;
                }

                var dx = (value - _xPrev) / Math.Max(1e-6f, dt);
                var aD = Alpha(_dCutoff, dt);
                var dxHat = Lerp(_dxPrev, dx, aD);
                var a = Alpha(_minCutoff + _beta * speed, dt);
                var xHat = Lerp(_xPrev, value, a);
                _xPrev = xHat;
                _dxPrev = dxHat;
                return xHat;
            }

            private static float Alpha(float cutoff, float dt)
            {
                var tau = 1f / (2f * (float)Math.PI * Math.Max(1e-3f, cutoff));
                return 1f / (1f + tau / Math.Max(1e-6f, dt));
            }

            private static float Lerp(float a, float b, float t) => a + (b - a) * t;
        }

        private sealed class RealtimeBrushTipState
        {
            public float LastRawX { get; set; }
            public float LastRawY { get; set; }
            public long LastTimestampMs { get; set; }
            public long LastTouchInputTimestampTicks { get; set; }
            public float SmoothedSampleRateHz { get; set; } = 120f;
            public bool SawPressureVariation { get; set; }
            public bool HasSeed { get; set; }
            public bool HasTouchPoint { get; set; }
            public Point PreviousTouchPoint { get; set; }
            public Point LastTouchPoint { get; set; }
            public bool HasTouchDirection { get; set; }
            public Vector LastTouchDirection { get; set; }
            public float LastSmoothX { get; set; }
            public float LastSmoothY { get; set; }
            public float LastSmoothPressure { get; set; } = 0.5f;
            public OneEuroFilter FilterX { get; } = new OneEuroFilter(1.2f, 0.015f, 1f);
            public OneEuroFilter FilterY { get; } = new OneEuroFilter(1.2f, 0.015f, 1f);
            public OneEuroFilter FilterPressure { get; } = new OneEuroFilter(1f, 0.02f, 1f);
            public InkeysStrokeWidthEstimator WidthEstimator { get; set; }
            public double EstimatorTimeSeconds { get; set; }
        }

        private static long RealtimeNowMs() => Environment.TickCount64;

        private static float RealtimeClamp(float x, float min, float max)
        {
            if (x < min) return min;
            if (x > max) return max;
            return x;
        }

        private static float WidthToPressure(float width, float baseWidth)
        {
            if (baseWidth <= 1e-4f) return 0.5f;
            return InkeysStrokeWidthEstimator.ScaleToPressureFactor(width / baseWidth);
        }

        private bool ShouldUseRealtimeVelocityBrushTip()
        {
            if (Settings?.Canvas == null) return false;
            return Settings.Canvas.PointerBrushTipMode == 0
                && Settings.Canvas.InkStyle != 2
                && !Settings.Canvas.DisablePressure
                && !IsFixedWidthInkToolActive();
        }

        private bool ShouldUseRealtimeVelocityBrushTipForTouch()
        {
            return IsWpfCustomWetInkEffective
                && ShouldUseRealtimeVelocityBrushTip()
                && drawingShapeMode == 0
                && !isPalmEraserActive;
        }

        internal bool ShouldUseRealtimeVelocityBrushTipForMouse()
        {
            // 鼠标实时笔锋启动后会把 InkCanvas 切到 None，由 StrokeVisual 手动采集；
            // 因此不能在持续采样条件中要求 Ink 模式。选择模式由鼠标事件入口拦截。
            return IsWpfCustomWetInkEffective
                   && ShouldUseRealtimeVelocityBrushTip()
                   && drawingShapeMode == 0
                   && !isPalmEraserActive;
        }

        private bool IsFixedWidthInkToolActive()
            => IsFixedWidthInkToolActive(inkCanvas?.DefaultDrawingAttributes);

        private bool IsFixedWidthInkToolActive(DrawingAttributes attributes)
        {
            if (penType == 1 || penType == 2)
                return true;
            return attributes != null
                   && (attributes.IsHighlighter || attributes.StylusTip == StylusTip.Rectangle);
        }

        private static bool IsFixedWidthDrawingAttributes(DrawingAttributes attributes)
            => attributes != null
               && (attributes.IgnorePressure
                   || attributes.IsHighlighter
                   || attributes.StylusTip == StylusTip.Rectangle);

        private static bool IsFixedWidthStroke(StrokeVisual strokeVisual)
            => strokeVisual?.IsLaserStroke == true
               || IsFixedWidthDrawingAttributes(strokeVisual?.DrawingAttributes);

        private bool IsFixedWidthStroke(Stroke stroke)
            => stroke != null
               && (penType == 2
                   || stroke.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid)
                   || IsFixedWidthDrawingAttributes(stroke.DrawingAttributes));

        /// <summary>
        /// 当前是否由 WPF 自绘管线接管普通笔迹。该判断只看湿墨后端，
        /// 不再把“模拟笔锋”或 RawInput 设置当作管线开关。
        /// </summary>
        private bool ShouldUseCustomWpfWetInkForTouch()
        {
            return IsWpfCustomWetInkEffective
                   && drawingShapeMode == 0
                   && !isPalmEraserActive;
        }

        internal bool ShouldUseCustomWpfWetInkForMouse()
        {
            return IsWpfCustomWetInkEffective
                   && drawingShapeMode == 0
                   && !isPalmEraserActive;
        }

        private bool ShouldUseCustomWpfRealtimeSmoothing()
        {
            return IsWpfCustomWetInkEffective
                   && IsRealtimeInkSmoothingEnabled
                   && drawingShapeMode == 0
                   && !isPalmEraserActive;
        }

        internal bool ShouldUseManualLaserStrokeCollection()
        {
            bool useWpfInkCanvasNativeLaser =
                IsWinRtInkEffective
                && Settings?.Canvas?.WinRtLaserWetBackend
                    == WinRtLaserWetBackend.WpfInkCanvas;
            return penType == 2
                   && !useWpfInkCanvasNativeLaser
                   && Settings?.Canvas?.EnableInkFade == true
                   && drawingShapeMode == 0
                   && !isPalmEraserActive
                   && inkCanvas != null
                   && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                   && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                   && inkCanvas.EditingMode != InkCanvasEditingMode.Select;
        }

        /// <summary>
        /// WinRT 下选择自绘（或未启用 RawInput）时，激光笔走 WPF 实时 3 层霓虹路径；
        /// 若用户开启了弹簧模型实时平滑（RawInputRealtimeSmoothing），让 WPF 激光笔共用同一套
        /// <see cref="RealtimeStrokeModeler"/>（Wobble + 弹簧-阻尼 + 360Hz 重采样 + 抬笔收尾 + 曲率预测）。
        /// </summary>
        internal bool ShouldUseWpfLaserSpringSmoothing()
        {
            return ShouldUseManualLaserStrokeCollection()
                   && IsRealtimeInkSmoothingEnabled;
        }

        private void StartWpfCustomRealtimeModeler(int strokeId, Point startPoint, long ticks = 0)
        {
            long resolvedTicks = ticks > 0 ? ticks : Stopwatch.GetTimestamp();
            var modeler = new RealtimeStrokeModeler();
            modeler.Reset(startPoint.X, startPoint.Y, resolvedTicks);
            _rawModelers[strokeId] = modeler;
        }

        private void BeginWpfLaserSpringStroke(StrokeVisual sv, int strokeId, Point startPoint, long ticks = 0)
        {
            if (sv == null) return;
            long resolvedTicks = ticks > 0 ? ticks : Stopwatch.GetTimestamp();
            var modeler = new RealtimeStrokeModeler();
            modeler.Reset(startPoint.X, startPoint.Y, resolvedTicks);
            _rawModelers[strokeId] = modeler;
            sv.ClearPrediction();
            AppendDirectTouchPoint(sv, strokeId, startPoint, 0.5f);
        }

        private void AppendWpfLaserSpringPoint(StrokeVisual sv, int strokeId, Point point, long ticks = 0)
        {
            if (sv == null) return;
            long resolvedTicks = ticks > 0 ? ticks : Stopwatch.GetTimestamp();
            if (!_rawModelers.TryGetValue(strokeId, out var modeler))
            {
                BeginWpfLaserSpringStroke(sv, strokeId, point, resolvedTicks);
                return;
            }

            _rawModelerOutput.Clear();
            int added = modeler.Update(point.X, point.Y, resolvedTicks, _rawModelerOutput);
            if (added == 0)
            {
                AppendDirectTouchPoint(sv, strokeId, point, 0.5f);
                sv.ClearPrediction();
                return;
            }

            for (int i = 0; i < added; i++)
                AppendDirectTouchPoint(sv, strokeId, _rawModelerOutput[i], 0.5f);

            if (IsRealtimeInkPredictionEnabled)
            {
                double ageSeconds = Math.Max(0.0,
                    (Stopwatch.GetTimestamp() - modeler.LastInputTimestamp)
                    / (double)Stopwatch.Frequency);
                modeler.BuildPrediction(ageSeconds, _rawPredictionOutput);
                sv.SetPredictionPoints(_rawPredictionOutput);
            }
            else
            {
                sv.ClearPrediction();
            }
        }

        private void FinishWpfLaserSpringStroke(StrokeVisual sv, int strokeId)
        {
            if (_rawModelers.TryGetValue(strokeId, out var finishModeler))
            {
                _rawModelerOutput.Clear();
                if (finishModeler.Finish(_rawModelerOutput) > 0 && sv != null)
                {
                    for (int i = 0; i < _rawModelerOutput.Count; i++)
                        AppendDirectTouchPoint(sv, strokeId, _rawModelerOutput[i], 0.5f);
                }
                if (sv?.Stroke != null
                    && !sv.Stroke.ContainsPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid))
                {
                    sv.Stroke.AddPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid, true);
                }
                _rawModelers.Remove(strokeId);
            }
            sv?.ClearPrediction();
        }

        /// <summary>
        /// 将一条 WPF 输入采样送进共享平滑模型。位置由 RealtimeStrokeModeler 输出，
        /// 笔宽仍按当前设备策略交给实时笔锋估算器或原始压力处理。
        /// </summary>
        private bool AppendWpfCustomSmoothedSample(
            StrokeVisual strokeVisual,
            int strokeId,
            Point point,
            float rawPressure,
            long ticks,
            bool mouseInput = false)
        {
            if (strokeVisual == null) return false;
            if (!_rawModelers.TryGetValue(strokeId, out var modeler))
                return false;

            long resolvedTicks = ticks > 0 ? ticks : Stopwatch.GetTimestamp();
            bool hadRawPoint = modeler.HasRawPoint;
            Point previousRaw = modeler.LastRawPoint;
            long previousTicks = modeler.LastInputTimestamp;

            _rawModelerOutput.Clear();
            int added = modeler.Update(point.X, point.Y, resolvedTicks, _rawModelerOutput);
            if (added <= 0)
            {
                AppendDirectTouchPoint(strokeVisual, strokeId, point, rawPressure);
                strokeVisual.ClearPrediction();
                return true;
            }

            float eventSpeed = 0f;
            if (hadRawPoint)
            {
                double elapsedSeconds = Math.Max(
                    1.0 / 600.0,
                    (resolvedTicks - previousTicks) / (double)Stopwatch.Frequency);
                eventSpeed = (float)((point - previousRaw).Length / elapsedSeconds);
            }

            const float modelerOutputDt = 1f / 360f;
            bool velocityBrushTip = !IsFixedWidthStroke(strokeVisual) && (mouseInput
                ? ShouldUseRealtimeVelocityBrushTipForMouse()
                : ShouldUseRealtimeVelocityBrushTipForTouch());
            for (int i = 0; i < added; i++)
            {
                var smoothed = _rawModelerOutput[i];
                bool appended = velocityBrushTip
                    && TryAppendRealtimeVelocityBrushTipPointCore(
                        strokeVisual,
                        strokeId,
                        smoothed,
                        rawPressure,
                        eventSpeed,
                        modelerOutputDt,
                        updateSampleRate: false,
                        useMidPointChain: false,
                        usePositionFilter: false);
                if (!appended)
                    AppendDirectTouchPoint(strokeVisual, strokeId, smoothed, rawPressure);
            }

            if (IsRealtimeInkPredictionEnabled)
            {
                double ageSeconds = Math.Max(
                    0.0,
                    (Stopwatch.GetTimestamp() - modeler.LastInputTimestamp)
                    / (double)Stopwatch.Frequency);
                modeler.BuildPrediction(ageSeconds, _rawPredictionOutput);
                strokeVisual.SetPredictionPoints(_rawPredictionOutput);
            }
            else
            {
                strokeVisual.ClearPrediction();
            }
            return true;
        }

        private void FinishWpfCustomRealtimeModeler(
            StrokeVisual strokeVisual,
            int strokeId,
            float rawPressure = -1f,
            bool mouseInput = false)
        {
            if (!_rawModelers.TryGetValue(strokeId, out var modeler))
            {
                strokeVisual?.ClearPrediction();
                return;
            }

            if (rawPressure < 0f)
            {
                var points = strokeVisual?.Stroke?.StylusPoints;
                rawPressure = points != null && points.Count > 0
                    ? points[points.Count - 1].PressureFactor
                    : 0.5f;
            }
            rawPressure = Math.Clamp(rawPressure, 0f, 1f);

            _rawModelerOutput.Clear();
            int added = modeler.Finish(_rawModelerOutput);
            for (int i = 0; i < added; i++)
            {
                var tailPoint = _rawModelerOutput[i];
                bool appended = false;
                bool velocityBrushTip = !IsFixedWidthStroke(strokeVisual) && (mouseInput
                    ? ShouldUseRealtimeVelocityBrushTipForMouse()
                    : ShouldUseRealtimeVelocityBrushTipForTouch());
                if (velocityBrushTip)
                {
                    appended = TryAppendRealtimeVelocityBrushTipPointCore(
                        strokeVisual,
                        strokeId,
                        tailPoint,
                        rawPressure,
                        0f,
                        1f / 360f,
                        updateSampleRate: false,
                        useMidPointChain: false,
                        usePositionFilter: false);
                }
                if (!appended)
                    AppendDirectTouchPoint(strokeVisual, strokeId, tailPoint, rawPressure);
            }

            if (strokeVisual?.Stroke != null
                && !strokeVisual.Stroke.ContainsPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid))
            {
                strokeVisual.Stroke.AddPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid, true);
            }
            _rawModelers.Remove(strokeId);
            strokeVisual?.ClearPrediction();
        }

        internal bool IsLaserFadeCommitStroke(Stroke stroke)
        {
            return Settings?.Canvas?.EnableInkFade == true
                   && stroke != null
                   && (penType == 2 || stroke.ContainsPropertyData(InkFadeManager.LaserRenderModeGuid));
        }

        private static bool IsTouchStylusDevice(StylusDevice stylusDevice)
        {
            return stylusDevice?.TabletDevice?.Type == TabletDeviceType.Touch;
        }

        private void BeginTouchInkInput()
        {
            if (inkCanvas == null) return;
            if (!_hasStoredInkCanvasManipulationStateForTouchInk)
            {
                // 手掌先落下时 inkCanvas.IsManipulationEnabled 已被手掌擦暂存为 true；
                // 后落下的手指要保存真正的手掌前状态，手掌抬起后才能正确恢复。
                _isInkCanvasManipulationEnabledBeforeTouchInk = isPalmEraserActive
                    ? _palmPreviousManipulation
                    : inkCanvas.IsManipulationEnabled;
                _hasStoredInkCanvasManipulationStateForTouchInk = true;
            }
            inkCanvas.IsManipulationEnabled = false;
        }

        private void EndTouchInkInputIfIdle()
        {
            if (inkCanvas == null || isPalmEraserActive) return;
            if ((_activeRealtimeTouchStrokeIds?.Count ?? 0) != 0 ||
                (_activeRealtimeStylusStrokeIds?.Count ?? 0) != 0 ||
                (_activeTouchStrokeIds?.Count ?? 0) != 0)
                return;
            if (_isVideoPresenterSpecialMode && ((dec?.Count ?? 0) != 0 || (_boothDownTouchIds?.Count ?? 0) != 0))
                return;
            if (!_hasStoredInkCanvasManipulationStateForTouchInk)
                return;
            inkCanvas.IsManipulationEnabled = _isInkCanvasManipulationEnabledBeforeTouchInk;
            _hasStoredInkCanvasManipulationStateForTouchInk = false;
        }

        /// <summary>
        /// 强制清空触摸活动集合，作为异常失活路径（TouchLeave / PointerCaptureLost /
        /// LostFocus / Deactivated 等没有对应 TouchUp 的场景）的兜底。
        /// 不修改其他触摸状态，避免与既有 dec.Clear / dec.Remove 兜底产生不一致。
        /// </summary>
        internal void AbortAllActiveTouchInputs()
        {
            bool hadActiveInput = HasAbortableTouchState();
            if (hadActiveInput)
                LogAbortDump("AbortAllActiveTouchInputs");
            ResetPalmEraser();
            // 失活/手势接管时结束多指擦除，线擦预览按已完成的擦除提交。
            try { CancelActiveEraserPointersForGesture(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            try { CancelShapeDrawSessions(); }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            // 窗口失活/切换模式时 raw 可能收不到本次抬手的 Up。
            // 不清理会留下活动触点或手势完成标记，下一次书写要等 3 秒超时才恢复。
            try { AbortRawContacts(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            FlushRetiringVisualCanvases();
            if (_activeRealtimeTouchStrokeIds.Count > 0)
            {
                foreach (var strokeId in _activeRealtimeTouchStrokeIds)
                    RealtimeInkFrameScheduler.Cancel(StrokeVisualList.TryGetValue(strokeId, out var sv) ? sv : null);
                _activeRealtimeTouchStrokeIds.Clear();
            }
            if (_activeRealtimeStylusStrokeIds.Count > 0)
                _activeRealtimeStylusStrokeIds.Clear();
            if (_activeTouchStrokeIds.Count > 0)
                _activeTouchStrokeIds.Clear();
            if (_realtimeBrushTipStates.Count > 0)
                _realtimeBrushTipStates.Clear();
            if (_rawModelers.Count > 0)
                _rawModelers.Clear();
            foreach (var timerEntry in _pauseStraightenTimers)
            {
                timerEntry.Value.Stop();
            }
            _pauseStraightenTimers.Clear();
            EndTouchInkInputIfIdle();

            if (_isVideoPresenterSpecialMode)
            {
                _boothDownTouchIds.Clear();
                dec.Clear();
                RestoreBoothInkEditingMode("abort-touch");
            }
        }

        private bool HasAbortableTouchState()
        {
            if (_activeTouchStrokeIds.Count > 0
                || _activeRealtimeTouchStrokeIds.Count > 0
                || _activeRealtimeStylusStrokeIds.Count > 0
                || _realtimeBrushTipStates.Count > 0
                || _pauseStraightenTimers.Count > 0
                || (_shapeDrawSessions?.Count ?? 0) > 0
                || (_activeErasers?.Count ?? 0) > 0
                || (_pendingLineEraseStrokes?.Count ?? 0) > 0
                || _rawContacts.Count > 0
                || _canvasGestureContacts.Count > 0
                || _rawPalmActive || _rawPalmGroupActive
                || isPalmEraserActive || _palmGroupErasing
                || (_palmContacts?.Count ?? 0) > 0)
            {
                return true;
            }

            return _isVideoPresenterSpecialMode
                && (_boothDownTouchIds.Count > 0 || (dec?.Count ?? 0) > 0);
        }

        internal bool ShouldKeepWpfEditingModeNoneForManualInk()
        {
            return ShouldKeepWpfEditingModeNoneForRawInput()
                   || ShouldUseManualLaserStrokeCollection();
        }

        internal void EnsureRealtimeStylusPipelineBinding()
        {
            if (inkCanvas == null) return;
            // 课件套索沿用逻辑 select，不能被设置刷新重新打开内建墨迹采集。
            if (_presentationElementSelection || IsExternalAnnotationActive)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                return;
            }

            inkCanvas.StylusDown -= MainWindow_StylusDown;
            inkCanvas.StylusMove -= MainWindow_StylusMove;
            inkCanvas.StylusUp -= MainWindow_StylusUp;

            inkCanvas.StylusDown += MainWindow_StylusDown;
            inkCanvas.StylusMove += MainWindow_StylusMove;
            inkCanvas.StylusUp += MainWindow_StylusUp;

            if (IsBoardRoamingMode)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                return;
            }

            // 视频展台的非笔工具不能被这里"恢复"成 Ink：
            // 漫游/套索/光标必须保持各自的编辑模式，橡皮与图形也由各自路径管理。
            if (_isVideoPresenterSpecialMode && ResolveLogicalInkTool() != LogicalInkTool.Pen)
                return;

            // 展台笔工具由 RawInput 接管时，WPF InkCanvas 必须保持 None，
            // 否则 DynamicRenderer 会和 RawInput 自绘同时起墨。
            if (_isVideoPresenterSpecialMode && RawBoothWpfInkMustStayNone)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                return;
            }

            // 光标模式下绝不能把 EditingMode.None "恢复"成 Ink。
            if (string.Equals(_currentToolMode, "cursor", StringComparison.OrdinalIgnoreCase))
                return;

            // WinRT 原生湿墨由覆盖层接收 WM_POINTER，WPF InkCanvas 必须保持 None，
            // 避免同一笔同时进入系统 InkPresenter 与 WPF DynamicRenderer。
            if (IsWinRtInkEffective && ShouldRunWinRTInkForCurrentTool())
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                return;
            }

            // 手动 StrokeVisual 采集（实时笔锋 / 实时激光笔 / 多指书写）要求 InkCanvas 自身不收集笔画；
            // 其余情况保持 Ink，由 InkCanvas 内建采集，两者不可同时生效。
            var isManualStylusCollection = ShouldUseCustomWpfWetInkForTouch()
                                           || ShouldUseManualLaserStrokeCollection()
                                           || isInMultiTouchMode;
            if (isManualStylusCollection
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.IsManipulationEnabled = true;
            }
            else if (!isManualStylusCollection
                     && inkCanvas.EditingMode == InkCanvasEditingMode.None)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                inkCanvas.IsManipulationEnabled = true;
            }
        }

        private void InitializeRealtimeBrushTipState(int stylusId, StylusDownEventArgs e)
        {
            if (!ShouldUseRealtimeVelocityBrushTipForTouch())
            {
                _realtimeBrushTipStates.Remove(stylusId);
                return;
            }

            var startPoint = e.GetPosition(inkCanvas);
            _realtimeBrushTipStates[stylusId] = new RealtimeBrushTipState
            {
                LastRawX = (float)startPoint.X,
                LastRawY = (float)startPoint.Y,
                LastTimestampMs = RealtimeNowMs(),
                LastTouchInputTimestampTicks = Stopwatch.GetTimestamp(),
                HasTouchPoint = true,
                LastTouchPoint = startPoint
            };
        }

        private void InitializeRealtimeBrushTipStateFromPoint(int strokeId, Point startPoint)
        {
            if (!ShouldUseRealtimeVelocityBrushTipForTouch() && strokeId != MouseRealtimeStrokeId)
            {
                _realtimeBrushTipStates.Remove(strokeId);
                return;
            }
            if (!ShouldUseRealtimeVelocityBrushTipForMouse() && strokeId == MouseRealtimeStrokeId)
            {
                _realtimeBrushTipStates.Remove(strokeId);
                return;
            }

            _realtimeBrushTipStates[strokeId] = new RealtimeBrushTipState
            {
                LastRawX = (float)startPoint.X,
                LastRawY = (float)startPoint.Y,
                LastTimestampMs = RealtimeNowMs(),
                LastTouchInputTimestampTicks = Stopwatch.GetTimestamp(),
                HasTouchPoint = true,
                LastTouchPoint = startPoint
            };
        }

        private void CleanupRealtimeBrushTipState(int stylusId)
        {
            _realtimeBrushTipStates.Remove(stylusId);
        }

        private float GetRealtimeBrushTipMinDistance(float smoothedSampleRateHz)
        {
            var baseMinDist = smoothedSampleRateHz > 160f ? 0.35f
                : smoothedSampleRateHz > 90f ? 0.25f
                : 0.15f;
            var scale = RealtimeClamp((float)Settings.Canvas.RealtimeBrushTipMinDistanceScale, 0f, 2f);
            return baseMinDist * scale;
        }

        private static IEnumerable<Point> InterpolateTouchPoints(Point from, Point to, double spacing = 1.2)
        {
            var dx = to.X - from.X;
            var dy = to.Y - from.Y;
            var distance = Math.Sqrt(dx * dx + dy * dy);
            var safeSpacing = Math.Max(0.1, spacing);
            var steps = Math.Min(24, Math.Max(1, (int)Math.Ceiling(distance / safeSpacing)));
            for (var i = 1; i <= steps; i++)
            {
                var t = (double)i / steps;
                yield return new Point(from.X + dx * t, from.Y + dy * t);
            }
        }

        private static IEnumerable<Point> InterpolateTouchPoints(
            RealtimeBrushTipState state,
            Point to,
            double spacing = 1.2)
        {
            if (!state.HasTouchDirection)
            {
                foreach (var p in InterpolateTouchPoints(state.LastTouchPoint, to, spacing))
                    yield return p;
                yield break;
            }

            var from = state.LastTouchPoint;
            var chord = to - from;
            var distance = chord.Length;
            if (distance < 0.1)
                yield break;

            var incoming = state.LastTouchDirection;
            if (incoming.LengthSquared > 0.0001)
            {
                incoming.Normalize();
                var current = chord;
                current.Normalize();
                var dot = Math.Max(-1, Math.Min(1, incoming.X * current.X + incoming.Y * current.Y));
                var angle = Math.Acos(dot);
                if (angle < Math.PI * 0.72)
                {
                    var tangentLength = Math.Min(distance * 0.45, 18);
                    var c1 = from + incoming * tangentLength;
                    var c2 = to - current * tangentLength;
                    var safeSpacing = Math.Max(0.1, spacing);
                    var steps = Math.Min(24, Math.Max(1, (int)Math.Ceiling(distance / safeSpacing)));
                    for (var i = 1; i <= steps; i++)
                    {
                        var t = (double)i / steps;
                        var u = 1 - t;
                        yield return new Point(
                            u * u * u * from.X + 3 * u * u * t * c1.X + 3 * u * t * t * c2.X + t * t * t * to.X,
                            u * u * u * from.Y + 3 * u * u * t * c1.Y + 3 * u * t * t * c2.Y + t * t * t * to.Y);
                    }
                    yield break;
                }
            }

            foreach (var p in InterpolateTouchPoints(from, to, spacing))
                yield return p;
        }

        private static void UpdateTouchInterpolationState(RealtimeBrushTipState state, Point point)
        {
            var delta = point - state.LastTouchPoint;
            if (delta.LengthSquared > 0.0001)
            {
                state.PreviousTouchPoint = state.LastTouchPoint;
                state.LastTouchDirection = delta;
                state.HasTouchDirection = true;
            }
            state.LastTouchPoint = point;
        }

        /// <summary>
        /// 直接追加一个设备采样点，不做插值。
        /// <para>raw 触摸/鼠标拿到的就是设备当前采样点，合成中间点只会成倍增加墨迹点数
        /// 和每帧重绘量，并不会让轨迹更接近真实手指位置。多指书写时这个开销是 ×N 的。</para>
        /// </summary>
        private void AppendDirectTouchPoint(StrokeVisual strokeVisual, int strokeId,
            Point point, float pressure)
        {
            if (strokeVisual == null) return;

            // 设备不上报压感时（本机触摸屏恒 0.00）取 0.5：0.5 是 WPF 渲染的中性压力，
            // 恒 0 会被压感渲染整体缩细，正是「抬手后粗细变化」的来源之一。
            var safePressure = pressure <= 0f ? 0.5f : (pressure > 1f ? 1f : pressure);
            if (strokeVisual.DrawingAttributes?.IgnorePressure == true)
                safePressure = 0.5f;

            if (!_realtimeBrushTipStates.TryGetValue(strokeId, out var state))
            {
                _realtimeBrushTipStates[strokeId] = new RealtimeBrushTipState
                {
                    HasTouchPoint = true,
                    LastTouchPoint = point
                };
                strokeVisual.Add(new StylusPoint(point.X, point.Y, safePressure));
                return;
            }

            strokeVisual.Add(new StylusPoint(point.X, point.Y, safePressure));
            UpdateTouchInterpolationState(state, point);
        }

        private void AppendTouchSample(StrokeVisual strokeVisual, int strokeId, Point point) =>
            AppendDirectTouchPoint(strokeVisual, strokeId, point, 0.5f);

        /// <summary>
        /// Enumerates all coalesced intermediate touch samples followed by the current sample.
        /// </summary>
        internal static IEnumerable<Point> EnumerateTouchMovePoints(
            IEnumerable<Point> intermediatePoints,
            Point currentPoint) =>
            EnumerateTouchEventPoints(intermediatePoints, currentPoint);

        /// <summary>
        /// Enumerates WPF's coalesced touch samples in input order and appends the current
        /// position when it is not already the final intermediate sample.
        /// </summary>
        internal static IEnumerable<Point> EnumerateTouchEventPoints(
            IEnumerable<Point> intermediatePoints,
            Point currentPoint)
        {
            var hasLastPoint = false;
            var lastPoint = new Point();

            if (intermediatePoints != null)
            {
                foreach (var point in intermediatePoints)
                {
                    hasLastPoint = true;
                    lastPoint = point;
                    yield return point;
                }
            }

            if (!hasLastPoint || !AreTouchPointsEqual(lastPoint, currentPoint))
                yield return currentPoint;
        }

        private static bool AreTouchPointsEqual(Point left, Point right)
        {
            const double tolerance = 0.0001;
            return Math.Abs(left.X - right.X) <= tolerance
                && Math.Abs(left.Y - right.Y) <= tolerance;
        }

        /// <summary>
        /// Replays the samples reported by a WPF TouchMove/TouchUp event. Raw coordinates are
        /// kept unchanged; realtime velocity receives evenly distributed timestamps because
        /// WPF intermediate TouchPoint values do not carry per-sample timestamps.
        /// </summary>
        private bool AppendWpfTouchEventSamples(int strokeId, TouchEventArgs e)
        {
            if (!StrokeVisualList.TryGetValue(strokeId, out var strokeVisual) || strokeVisual == null)
                return false;

            var currentPoint = e.GetTouchPoint(inkCanvas).Position;
            var points = EnumerateTouchEventPoints(
                e.GetIntermediateTouchPoints(inkCanvas)?.Select(sample => sample.Position),
                currentPoint).ToList();

            if (_rawModelers.TryGetValue(strokeId, out var existingModeler)
                && existingModeler.HasRawPoint)
            {
                while (points.Count > 0 && AreTouchPointsEqual(points[0], existingModeler.LastRawPoint))
                    points.RemoveAt(0);
            }
            else if (_realtimeBrushTipStates.TryGetValue(strokeId, out var previousState)
                     && previousState.HasTouchPoint)
            {
                // Intermediate samples may repeat the last point already appended by the previous
                // WPF event. Skip only that leading overlap; preserve the order and coordinates
                // of every new sample in this event.
                while (points.Count > 0 && AreTouchPointsEqual(points[0], previousState.LastTouchPoint))
                    points.RemoveAt(0);
            }
            if (points.Count == 0)
                return false;

            if (_activeRealtimeTouchStrokeIds.Contains(strokeId))
            {
                _realtimeBrushTipStates.TryGetValue(strokeId, out var state);
                var previousTimestampTicks = state?.LastTouchInputTimestampTicks ?? 0L;
                var currentTimestampTicks = Stopwatch.GetTimestamp();
                // Keep synthetic per-sample timestamps strictly increasing without moving
                // the final timestamp ahead of the actual WPF event time.
                var minimumElapsedTicks = Math.Max(1L, (long)points.Count);
                var elapsedTicks = previousTimestampTicks > 0
                    ? Math.Max(minimumElapsedTicks, currentTimestampTicks - previousTimestampTicks)
                    : minimumElapsedTicks;
                var startTimestampTicks = previousTimestampTicks > 0
                    ? previousTimestampTicks
                    : currentTimestampTicks - elapsedTicks;
                var appended = false;

                for (var i = 0; i < points.Count; i++)
                {
                    var sampleTimestampTicks = startTimestampTicks
                        + (long)(elapsedTicks * ((i + 1d) / points.Count));
                    appended |= _rawModelers.ContainsKey(strokeId)
                        ? AppendWpfCustomSmoothedSample(
                            strokeVisual,
                            strokeId,
                            points[i],
                            0.5f,
                            sampleTimestampTicks)
                        : TryAppendRealtimeVelocityBrushTipInterpolatedPoints(
                            strokeVisual, strokeId, points[i], 0.5f, sampleTimestampTicks);
                }

                if (state != null)
                {
                    state.LastTouchInputTimestampTicks = currentTimestampTicks;
                    state.LastTouchPoint = currentPoint;
                    state.HasTouchPoint = true;
                }
                return appended;
            }

            if (_activeTouchStrokeIds.Contains(strokeId))
            {
                if (_rawModelers.TryGetValue(strokeId, out var modeler))
                {
                    var previousTicks = modeler.LastInputTimestamp;
                    var currentTicks = Stopwatch.GetTimestamp();
                    var minElapsed = Math.Max(1L, (long)points.Count);
                    var elapsed = previousTicks > 0
                        ? Math.Max(minElapsed, currentTicks - previousTicks)
                        : minElapsed;
                    var startTicks = previousTicks > 0
                        ? previousTicks
                        : currentTicks - elapsed;
                    for (var i = 0; i < points.Count; i++)
                    {
                        var sampleTicks = startTicks + (long)(elapsed * ((i + 1d) / points.Count));
                        if (strokeVisual.IsLaserStroke)
                            AppendWpfLaserSpringPoint(strokeVisual, strokeId, points[i], sampleTicks);
                        else
                            AppendWpfCustomSmoothedSample(
                                strokeVisual,
                                strokeId,
                                points[i],
                                0.5f,
                                sampleTicks);
                    }
                    return true;
                }

                foreach (var point in points)
                    AppendDirectTouchPoint(strokeVisual, strokeId, point, 0.5f);
                return true;
            }

            return false;
        }
        private bool TryAppendRealtimeVelocityBrushTipPoints(StrokeVisual strokeVisual, StylusEventArgs e)
        {
            if (!ShouldUseRealtimeVelocityBrushTipForTouch() || strokeVisual == null || e?.StylusDevice == null)
                return false;

            if (!_realtimeBrushTipStates.TryGetValue(e.StylusDevice.Id, out var state))
                return false;

            var stylusPointCollection = e.GetStylusPoints(this);
            if (stylusPointCollection == null || stylusPointCollection.Count == 0)
                return true;

            var startedAt = RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled ? Stopwatch.GetTimestamp() : 0L;
            var addedPointCount = 0L;
            try
            {
                var mix = RealtimeClamp((float)Settings.Canvas.VelocityBrushTipMix, 0f, 1f);
                var appended = false;
                var baseWidth = (float)Math.Max(0.35,
                    strokeVisual.Stroke?.DrawingAttributes?.Width ?? inkCanvas.DefaultDrawingAttributes.Width);

                foreach (StylusPoint rawPoint in stylusPointCollection)
                {
                    var nowMs = RealtimeNowMs();
                    var dtMs = Math.Max(1L, nowMs - state.LastTimestampMs);
                    var dt = dtMs / 1000f;
                    var sampleRate = 1f / Math.Max(1e-4f, dt);
                    state.SmoothedSampleRateHz = state.SmoothedSampleRateHz * 0.85f + sampleRate * 0.15f;

                    var rawX = (float)rawPoint.X;
                    var rawY = (float)rawPoint.Y;
                    var dx = rawX - state.LastRawX;
                    var dy = rawY - state.LastRawY;
                    var dist = (float)Math.Sqrt(dx * dx + dy * dy);
                    var speed = dist / dt;

                    var filteredX = state.FilterX.Filter(rawX, dt, speed);
                    var filteredY = state.FilterY.Filter(rawY, dt, speed);

                    var hwPressure = RealtimeClamp((float)rawPoint.PressureFactor, 0f, 1f);
                    if (Math.Abs(hwPressure - 0.5f) > 0.02f)
                        state.SawPressureVariation = true;
                    var usePressure = state.SawPressureVariation && hwPressure > 0f;

                    var width = baseWidth;
                    if (usePressure)
                        width *= 0.25f + 0.75f * hwPressure;
                    var speedNormalization = 1800f + state.SmoothedSampleRateHz * 3.5f;
                    width *= RealtimeClamp(1.15f - (speed / speedNormalization), 0.45f, 1.25f);
                    var speedPressure = WidthToPressure(width, baseWidth);

                    var pressure = usePressure
                        ? ((1f - mix) * hwPressure + mix * speedPressure)
                        : speedPressure;
                    pressure = RealtimeClamp(pressure, 0.08f, 1f);
                    pressure = state.FilterPressure.Filter(pressure, dt, speed);

                    var minDist = GetRealtimeBrushTipMinDistance(state.SmoothedSampleRateHz);
                    if (dist < minDist && state.HasSeed)
                    {
                        state.LastRawX = rawX;
                        state.LastRawY = rawY;
                        state.LastTimestampMs = nowMs;
                        continue;
                    }

                    if (!state.HasSeed)
                    {
                        state.HasSeed = true;
                        state.LastSmoothX = filteredX;
                        state.LastSmoothY = filteredY;
                        state.LastSmoothPressure = pressure;
                        strokeVisual.Add(new StylusPoint(filteredX, filteredY, pressure));
                        addedPointCount++;
                    }
                    else
                    {
                        // 采用中点链减抖：保持实时笔锋同时降低折线锯齿
                        var midX = (state.LastSmoothX + filteredX) * 0.5f;
                        var midY = (state.LastSmoothY + filteredY) * 0.5f;
                        var midPressure = (state.LastSmoothPressure + pressure) * 0.5f;
                        strokeVisual.Add(new StylusPoint(midX, midY, midPressure));
                        addedPointCount++;
                        state.LastSmoothX = filteredX;
                        state.LastSmoothY = filteredY;
                        state.LastSmoothPressure = pressure;
                    }

                    state.LastRawX = rawX;
                    state.LastRawY = rawY;
                    state.LastTimestampMs = nowMs;
                    appended = true;
                }

                var committedStroke = strokeVisual.Stroke;
                if (appended && committedStroke != null)
                {
                    if (committedStroke.DrawingAttributes != null)
                        committedStroke.DrawingAttributes.IgnorePressure = false;
                    if (!committedStroke.ContainsPropertyData(RealtimeVelocityBrushTipAppliedGuid))
                        committedStroke.AddPropertyData(RealtimeVelocityBrushTipAppliedGuid, true);
                }

                return true;
            }
            finally
            {
                if (startedAt != 0L)
                {
                    RealtimeInkPerformanceMonitor.RecordInputEvent(
                        strokeVisual,
                        stylusPointCollection.Count,
                        addedPointCount,
                        Stopwatch.GetTimestamp() - startedAt);
                }
            }
        }

        private bool TryAppendRealtimeVelocityBrushTipPoint(StrokeVisual strokeVisual, int strokeId, Point point, float rawPressure = 0.5f)
        {
            var startedAt = RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled ? Stopwatch.GetTimestamp() : 0L;
            var initialPointCount = strokeVisual?.Stroke?.StylusPoints.Count ?? 0;
            try
            {
                return TryAppendRealtimeVelocityBrushTipPointCore(strokeVisual, strokeId, point, rawPressure);
            }
            finally
            {
                if (startedAt != 0L)
                {
                    var finalPointCount = strokeVisual?.Stroke?.StylusPoints.Count ?? initialPointCount;
                    RealtimeInkPerformanceMonitor.RecordInputEvent(
                        strokeVisual,
                        1,
                        Math.Max(0, finalPointCount - initialPointCount),
                        Stopwatch.GetTimestamp() - startedAt);
                }
            }
        }

        private bool TryAppendRealtimeVelocityBrushTipPointCore(
            StrokeVisual strokeVisual,
            int strokeId,
            Point point,
            float rawPressure = 0.5f,
            float? motionSpeed = null,
            float? motionDt = null,
            bool updateSampleRate = true,
            bool useMidPointChain = true,
            bool usePositionFilter = true)
        {
            var allow = !IsFixedWidthStroke(strokeVisual) && (strokeId == MouseRealtimeStrokeId
                ? ShouldUseRealtimeVelocityBrushTipForMouse()
                : ShouldUseRealtimeVelocityBrushTipForTouch());
            if (!allow || strokeVisual == null)
                return false;
            if (!_realtimeBrushTipStates.TryGetValue(strokeId, out var state))
                return false;

            var nowMs = RealtimeNowMs();
            var measuredDt = Math.Max(1L, nowMs - state.LastTimestampMs) / 1000f;
            var dt = Math.Max(1e-4f, motionDt ?? measuredDt);
            if (updateSampleRate)
            {
                var sampleRate = 1f / dt;
                state.SmoothedSampleRateHz = state.SmoothedSampleRateHz * 0.85f + sampleRate * 0.15f;
            }
            var baseWidth = (float)Math.Max(0.35,
                strokeVisual.Stroke?.DrawingAttributes?.Width ?? inkCanvas.DefaultDrawingAttributes.Width);

            var rawX = (float)point.X;
            var rawY = (float)point.Y;
            var dx = rawX - state.LastRawX;
            var dy = rawY - state.LastRawY;
            var dist = (float)Math.Sqrt(dx * dx + dy * dy);
            var speed = Math.Max(0f, motionSpeed ?? dist / dt);

            var filteredX = usePositionFilter ? state.FilterX.Filter(rawX, dt, speed) : rawX;
            var filteredY = usePositionFilter ? state.FilterY.Filter(rawY, dt, speed) : rawY;

            rawPressure = RealtimeClamp(rawPressure, 0f, 1f);
            if (Math.Abs(rawPressure - 0.5f) > 0.02f)
                state.SawPressureVariation = true;

            bool isFixedWidthTool = IsFixedWidthStroke(strokeVisual) || IsFixedWidthInkToolActive();
            var sourceKind = strokeId == MouseRealtimeStrokeId
                ? StrokeInputSourceKind.Mouse
                : (state.SawPressureVariation ? StrokeInputSourceKind.Pen : StrokeInputSourceKind.Touch);

            float pressure;
            if (state.WidthEstimator == null)
            {
                var widthMode = InkeysStrokeWidthEstimator.ResolveMode(Settings, sourceKind, rawPressure, isFixedWidthTool);
                state.WidthEstimator = new InkeysStrokeWidthEstimator();
                state.EstimatorTimeSeconds = 0.0;
                pressure = state.WidthEstimator.Begin(
                    new Point(filteredX, filteredY),
                    baseWidth,
                    0.0,
                    widthMode,
                    rawPressure,
                    allowTouchHardwareUpgrade: sourceKind == StrokeInputSourceKind.Touch);
                if (strokeVisual.Stroke?.DrawingAttributes != null)
                    strokeVisual.Stroke.DrawingAttributes.IgnorePressure = widthMode == InkStrokeWidthMode.Fixed;
            }
            else
            {
                state.EstimatorTimeSeconds += dt;
                state.WidthEstimator.ObserveRawInput(new Point(rawX, rawY), rawPressure, state.EstimatorTimeSeconds);
                pressure = state.WidthEstimator.AppendModeledPoint(
                    new Point(filteredX, filteredY), rawPressure, state.EstimatorTimeSeconds);
            }

            var minDist = GetRealtimeBrushTipMinDistance(state.SmoothedSampleRateHz);
            if (dist < minDist && state.HasSeed && strokeId == MouseRealtimeStrokeId)
            {
                state.LastRawX = rawX;
                state.LastRawY = rawY;
                state.LastTimestampMs = nowMs;
                return true;
            }

            if (!state.HasSeed)
            {
                state.HasSeed = true;
                state.LastSmoothX = filteredX;
                state.LastSmoothY = filteredY;
                state.LastSmoothPressure = pressure;
                strokeVisual.Add(new StylusPoint(filteredX, filteredY, pressure));
            }
            else if (useMidPointChain)
            {
                // Stylus/mouse keep midpoint chain to reduce jaggedness.
                var midX = (state.LastSmoothX + filteredX) * 0.5f;
                var midY = (state.LastSmoothY + filteredY) * 0.5f;
                var midPressure = (state.LastSmoothPressure + pressure) * 0.5f;
                strokeVisual.Add(new StylusPoint(midX, midY, midPressure));
                state.LastSmoothX = filteredX;
                state.LastSmoothY = filteredY;
                state.LastSmoothPressure = pressure;
            }
            else
            {
                // Raw touch samples keep their reported coordinates without midpoint expansion.
                strokeVisual.Add(new StylusPoint(filteredX, filteredY, pressure));
                state.LastSmoothX = filteredX;
                state.LastSmoothY = filteredY;
                state.LastSmoothPressure = pressure;
            }

            state.LastRawX = rawX;
            state.LastRawY = rawY;
            state.LastTimestampMs = nowMs;
            return true;
        }

        private bool TryAppendRealtimeVelocityBrushTipSample(
            StrokeVisual strokeVisual,
            int strokeId,
            Point point,
            float rawPressure,
            long inputTimestampTicks) =>
            TryAppendRealtimeVelocityBrushTipInterpolatedPoints(
                strokeVisual,
                strokeId,
                point,
                rawPressure,
                inputTimestampTicks);

        private bool TryAppendRealtimeVelocityBrushTipInterpolatedPoints(
            StrokeVisual strokeVisual,
            int strokeId,
            Point point,
            float rawPressure = 0.5f,
            long? sampleTimestampTicks = null)
        {
            var inputTimestampTicks = sampleTimestampTicks ?? Stopwatch.GetTimestamp();
            if (!_realtimeBrushTipStates.TryGetValue(strokeId, out var state))
            {
                if (!_activeRealtimeTouchStrokeIds.Contains(strokeId))
                    return TryAppendRealtimeVelocityBrushTipPoint(strokeVisual, strokeId, point, rawPressure);

                state = new RealtimeBrushTipState
                {
                    LastRawX = (float)point.X,
                    LastRawY = (float)point.Y,
                    LastTimestampMs = RealtimeNowMs(),
                    LastTouchInputTimestampTicks = inputTimestampTicks,
                    HasTouchPoint = true,
                    LastTouchPoint = point
                };
                _realtimeBrushTipStates[strokeId] = state;
            }

            var startedAt = RealtimeInkPerformanceMonitor.IsDebugLoggingEnabled ? Stopwatch.GetTimestamp() : 0L;
            var initialPointCount = strokeVisual?.Stroke?.StylusPoints.Count ?? 0;
            try
            {
                var appended = false;
                var isTouchVelocity = _activeRealtimeTouchStrokeIds.Contains(strokeId);
                if (!state.HasTouchPoint)
                {
                    state.HasTouchPoint = true;
                    state.LastTouchPoint = point;
                    state.LastTouchInputTimestampTicks = inputTimestampTicks;
                    if (!isTouchVelocity)
                        return TryAppendRealtimeVelocityBrushTipPointCore(strokeVisual, strokeId, point, rawPressure);
                }
                if (isTouchVelocity)
                {
                    var touchInputTimestampTicks = inputTimestampTicks;
                    var eventDt = state.LastTouchInputTimestampTicks > 0
                        ? Math.Max(
                            0.001f,
                            (float)((touchInputTimestampTicks - state.LastTouchInputTimestampTicks)
                                    / (double)Stopwatch.Frequency))
                        : 1f / 60f;
                    var eventChord = point - state.LastTouchPoint;
                    var eventSpeed = (float)(eventChord.Length / eventDt);
                    var sampleRate = 1f / eventDt;
                    state.SmoothedSampleRateHz = state.SmoothedSampleRateHz * 0.85f + sampleRate * 0.15f;

                    // Preserve the WPF touch coordinate. Speed may affect pressure, but must not
                    // synthesize geometry or move the point through positional filtering.
                    appended = TryAppendRealtimeVelocityBrushTipPointCore(
                        strokeVisual,
                        strokeId,
                        point,
                        rawPressure,
                        eventSpeed,
                        eventDt,
                        false,
                        false,
                        false);

                    UpdateTouchInterpolationState(state, point);
                    state.LastTouchInputTimestampTicks = touchInputTimestampTicks;
                }
                else
                {
                    foreach (var p in InterpolateTouchPoints(state, point))
                    {
                        appended |= TryAppendRealtimeVelocityBrushTipPointCore(
                            strokeVisual,
                            strokeId,
                            p,
                            rawPressure);
                    }
                    UpdateTouchInterpolationState(state, point);
                }
                return appended;
            }
            finally
            {
                if (startedAt != 0L)
                {
                    var finalPointCount = strokeVisual?.Stroke?.StylusPoints.Count ?? initialPointCount;
                    RealtimeInkPerformanceMonitor.RecordInputEvent(
                        strokeVisual,
                        1,
                        Math.Max(0, finalPointCount - initialPointCount),
                        Stopwatch.GetTimestamp() - startedAt);
                }
            }
        }

        /// <summary>
        /// 保存画布上的非笔画元素（如图片、媒体元素等）
        /// </summary>
        /// <returns>返回保存的非笔画元素列表</returns>
        private List<UIElement> PreserveNonStrokeElements()
        {
            var preservedElements = new List<UIElement>();

            // 遍历inkCanvas的所有子元素，创建副本而不是直接引用
            for (int i = inkCanvas.Children.Count - 1; i >= 0; i--)
            {
                var child = inkCanvas.Children[i];

                // 保存图片、媒体元素等非笔画相关的UI元素
                if (child is Image || child is MediaElement || child is CanvasMediaControl ||
                    (child is Border border && border.Name != "EraserOverlayCanvas"))
                {
                    // CanvasMediaControl 直接保留原始引用，避免克隆导致播放状态丢失
                    if (child is CanvasMediaControl)
                    {
                        preservedElements.Add(child);
                        continue;
                    }

                    // 创建元素的深拷贝，避免直接引用导致的问题
                    var clonedElement = CloneUIElement(child);
                    if (clonedElement != null)
                    {
                        preservedElements.Add(clonedElement);
                    }
                }
            }

            return preservedElements;
        }

        /// <summary>
        /// 克隆UI元素，创建深拷贝
        /// </summary>
        private UIElement CloneUIElement(UIElement originalElement)
        {
            try
            {
                if (originalElement is Image originalImage)
                {
                    var clonedImage = new Image();

                    // 复制图片源
                    if (originalImage.Source is BitmapSource bitmapSource)
                    {
                        clonedImage.Source = bitmapSource;
                    }

                    // 复制属性
                    clonedImage.Width = originalImage.Width;
                    clonedImage.Height = originalImage.Height;
                    clonedImage.Stretch = originalImage.Stretch;
                    clonedImage.StretchDirection = originalImage.StretchDirection;
                    clonedImage.Name = originalImage.Name;
                    clonedImage.IsHitTestVisible = originalImage.IsHitTestVisible;
                    clonedImage.Focusable = originalImage.Focusable;
                    clonedImage.Cursor = originalImage.Cursor;
                    clonedImage.IsManipulationEnabled = originalImage.IsManipulationEnabled;

                    // 复制位置
                    InkCanvas.SetLeft(clonedImage, InkCanvas.GetLeft(originalImage));
                    InkCanvas.SetTop(clonedImage, InkCanvas.GetTop(originalImage));

                    // 复制变换
                    if (originalImage.RenderTransform != null)
                    {
                        clonedImage.RenderTransform = originalImage.RenderTransform.Clone();
                    }

                    return clonedImage;
                }
                else if (originalElement is CanvasMediaControl originalMediaControl)
                {
                    var clonedMediaControl = new CanvasMediaControl
                    {
                        Width = originalMediaControl.Width,
                        Height = originalMediaControl.Height,
                        Name = originalMediaControl.Name,
                        IsHitTestVisible = originalMediaControl.IsHitTestVisible,
                        Focusable = originalMediaControl.Focusable,
                        RenderTransform = originalMediaControl.RenderTransform?.Clone()
                    };

                    if (!string.IsNullOrWhiteSpace(originalMediaControl.SourcePath))
                    {
                        clonedMediaControl.Initialize(originalMediaControl.SourcePath, originalMediaControl.DisplayName);
                    }
                    clonedMediaControl.SetPlaybackRate(originalMediaControl.PlaybackRate);
                    clonedMediaControl.SetVolumeLevel(originalMediaControl.VolumeLevel);
                    var playbackPosition = originalMediaControl.GetPlaybackPositionOrNull();
                    if (playbackPosition.HasValue)
                    {
                        clonedMediaControl.SetPlaybackPosition(playbackPosition.Value);
                    }

                    InkCanvas.SetLeft(clonedMediaControl, InkCanvas.GetLeft(originalMediaControl));
                    InkCanvas.SetTop(clonedMediaControl, InkCanvas.GetTop(originalMediaControl));

                    return clonedMediaControl;
                }
                else if (originalElement is MediaElement originalMedia)
                {
                    var clonedMedia = new MediaElement
                    {
                        Source = originalMedia.Source,
                        Width = originalMedia.Width,
                        Height = originalMedia.Height,
                        Name = originalMedia.Name,
                        IsHitTestVisible = originalMedia.IsHitTestVisible,
                        Focusable = originalMedia.Focusable,
                        RenderTransform = originalMedia.RenderTransform?.Clone()
                    };

                    // 复制位置
                    InkCanvas.SetLeft(clonedMedia, InkCanvas.GetLeft(originalMedia));
                    InkCanvas.SetTop(clonedMedia, InkCanvas.GetTop(originalMedia));

                    return clonedMedia;
                }
                else if (originalElement is Border originalBorder)
                {
                    var clonedBorder = new Border
                    {
                        Width = originalBorder.Width,
                        Height = originalBorder.Height,
                        Name = originalBorder.Name,
                        IsHitTestVisible = originalBorder.IsHitTestVisible,
                        Focusable = originalBorder.Focusable,
                        Background = originalBorder.Background,
                        BorderBrush = originalBorder.BorderBrush,
                        BorderThickness = originalBorder.BorderThickness,
                        CornerRadius = originalBorder.CornerRadius,
                        RenderTransform = originalBorder.RenderTransform?.Clone()
                    };

                    // 复制位置
                    InkCanvas.SetLeft(clonedBorder, InkCanvas.GetLeft(originalBorder));
                    InkCanvas.SetTop(clonedBorder, InkCanvas.GetTop(originalBorder));

                    return clonedBorder;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"克隆UI元素失败: {ex.Message}", LogHelper.LogType.Error);
            }

            return null;
        }

        /// <summary>
        /// 恢复之前保存的非笔画元素到画布
        /// </summary>
        private void RestoreNonStrokeElements(List<UIElement> preservedElements)
        {
            if (preservedElements == null) return;

            foreach (var element in preservedElements)
            {
                try
                {
                    // 由于现在使用的是克隆的元素，不需要检查Parent属性
                    inkCanvas.Children.Add(element);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"恢复非笔画元素失败: {ex.Message}", LogHelper.LogType.Error);
                }
            }
        }

        /// <summary>
        /// 多点触控模式切换按钮的鼠标抬起事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">鼠标按钮事件参数</param>
        /// <remarks>
        /// 切换多点触控模式和单点触控模式，包括以下步骤：
        /// 1. 如果当前处于多点触控模式，则切换到单点触控模式
        ///    - 移除手写笔和触摸事件处理程序
        ///    - 添加触摸事件处理程序
        ///    - 设置InkCanvas编辑模式为Ink（如果当前不是橡皮擦模式）
        ///    - 保存并恢复非笔画元素
        ///    - 设置isInMultiTouchMode为false
        /// 2. 如果当前处于单点触控模式，则切换到多点触控模式
        ///    - 添加手写笔事件处理程序
        ///    - 添加触摸事件处理程序
        ///    - 移除触摸事件处理程序
        ///    - 设置InkCanvas编辑模式为None（如果当前不是橡皮擦模式）
        ///    - 保存并恢复非笔画元素
        ///    - 设置isInMultiTouchMode为true
        /// </remarks>
        private void BorderMultiTouchMode_MouseUp(object sender, MouseButtonEventArgs e)
        {
            if (isInMultiTouchMode)
            {
                inkCanvas.StylusDown -= MainWindow_StylusDown;
                inkCanvas.StylusMove -= MainWindow_StylusMove;
                inkCanvas.StylusUp -= MainWindow_StylusUp;
                inkCanvas.TouchDown -= MainWindow_TouchDown;
                inkCanvas.TouchDown += Main_Grid_TouchDown;
                if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                    && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                }
                // 保存非笔画元素（如图片）
                var preservedElements = PreserveNonStrokeElements();
                inkCanvas.Children.Clear();
                // 恢复非笔画元素
                RestoreNonStrokeElements(preservedElements);
                isInMultiTouchMode = false;

                if (palmEraserWasEnabledBeforeMultiTouch)
                {
                    Settings.Canvas.EnablePalmEraser = true;
                    SaveSettingsToFile();
                }
            }
            else
            {

                inkCanvas.StylusDown += MainWindow_StylusDown;
                inkCanvas.StylusMove += MainWindow_StylusMove;
                inkCanvas.StylusUp += MainWindow_StylusUp;
                inkCanvas.TouchDown += MainWindow_TouchDown;
                inkCanvas.TouchDown -= Main_Grid_TouchDown;
                if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                    && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                }
                // 保存非笔画元素（如图片）
                var preservedElements = PreserveNonStrokeElements();
                inkCanvas.Children.Clear();
                // 恢复非笔画元素
                RestoreNonStrokeElements(preservedElements);
                isInMultiTouchMode = true;

                palmEraserWasEnabledBeforeMultiTouch = Settings.Canvas.EnablePalmEraser;
                Settings.Canvas.EnablePalmEraser = false;
                SaveSettingsToFile();
            }
        }

        /// <summary>
        /// 主窗口的触摸按下事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">触摸事件参数</param>
        /// <remarks>
        /// 处理触摸按下事件，包括以下逻辑：
        /// 1. 如果当前处于橡皮擦模式或选择模式，则直接返回
        /// 2. 如果当前没有隐藏子面板，则隐藏子面板
        /// 3. 如果当前处于图形绘制模式，则：
        ///    - 设置InkCanvas编辑模式为None
        ///    - 设置触摸状态为按下
        ///    - 禁用浮动栏和黑板UI网格的命中测试
        ///    - 设置起始点坐标
        ///    - 直接返回
        /// 4. 否则，设置触摸按下点的编辑模式为None
        /// 5. 如果当前不是橡皮擦模式，则设置InkCanvas编辑模式为None
        /// </remarks>
        private void MainWindow_TouchDown(object sender, TouchEventArgs e)
        {
            if (IsExternalAnnotationActive) return;
            if (IsBoardRoamingMode) return;
            if (_canvasGestureOwnsTouchInput)
            {
                e.Handled = true;
                return;
            }

            // 视频展台特殊模式：所有触摸交给 VideoPresenterSpecialModeContainer 的 Manipulation 处理，
            // 不进入下面的 EditingMode 切换逻辑（避免把 Ink 切到 None 干扰预览绘制）。
            if (_isVideoPresenterSpecialMode) return;

            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                || inkCanvas.EditingMode == InkCanvasEditingMode.Select) return;

            if (!isHidingSubPanelsWhenInking)
            {
                isHidingSubPanelsWhenInking = true;
                HideSubPanels(); // 书写时自动隐藏二级菜单
            }

            if (drawingShapeMode != 0)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;

                isTouchDown = true;
                BlackboardUIGridForInkReplay.IsHitTestVisible = false;

                // 设置起始点
                if (NeedUpdateIniP()) iniP = e.GetTouchPoint(inkCanvas).Position;

                return;
            }

            // 只保留普通橡皮逻辑
            TouchDownPointsList[e.TouchDevice.Id] = InkCanvasEditingMode.None;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
            }
        }

        /// <summary>
        /// 主窗口的手写笔按下事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">手写笔按下事件参数</param>
        /// <remarks>
        /// 处理手写笔按下事件，包括以下逻辑：
        /// 1. 检查手写笔点击是否发生在浮动栏区域，如果是则允许事件传播到浮动栏按钮并返回
        /// 2. 根据手写笔是否倒置自动切换橡皮擦/画笔模式：
        ///    - 如果手写笔倒置，设置编辑模式为EraseByPoint
        ///    - 如果手写笔正常：
        ///       - 如果当前处于图形绘制模式，设置编辑模式为None，设置触摸状态为按下，禁用浮动栏和黑板UI网格的命中测试，设置起始点坐标并返回
        ///       - 如果当前不是线擦模式，设置编辑模式为Ink
        ///       - 否则，保持当前线擦模式
        /// 3. 捕获手写笔输入
        /// 4. 禁用浮动栏和黑板UI网格的命中测试
        /// 5. 根据编辑模式设置光标
        /// 6. 如果当前处于橡皮擦模式或选择模式，则直接返回
        /// 7. 设置触摸按下点的编辑模式为None
        /// </remarks>
        private void MainWindow_StylusDown(object sender, StylusDownEventArgs e)
        {
            if (ShouldSkipRawOwnedPenStylusEvent(e, isUp: false)) return;
            NoteDebugStylus(e);
            if (IsExternalAnnotationActive) return;
            if (IsBoardRoamingMode) return;
            if (IsBoothPreviewPointerTool()) return;
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select) return;
            if (IsTouchStylusDevice(e.StylusDevice))
                return;
            if (_canvasGestureOwnsTouchInput)
            {
                e.Handled = true;
                return;
            }

            // 浮动工具栏已经是独立窗口：能到达主窗口的笔事件一定不在工具栏可视像素上
            // （alpha=0 才穿透到这里），直接按画布书写处理，不再用矩形包围盒二次拦截。
            if (IsCurrentPageFrozen)
            {
                TryBlockFrozenPageMutation("书写或擦除");
                e.Handled = true;
                return;
            }


            // 根据是否为笔尾自动切换橡皮擦/画笔模式
            if (e.StylusDevice.Inverted)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.EraseByPoint;
            }
            else
            {
                if (drawingShapeMode != 0)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    inkCanvas.CaptureStylus();
                    _activeShapeStylusId = e.StylusDevice.Id;
                    isTouchDown = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = false;

                    // 设置起始点
                    if (NeedUpdateIniP()) iniP = e.GetPosition(inkCanvas);

                    return;
                }
                if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
                {
                    // Ink 模式下 InkCanvas 内建采集笔画（TouchDownPointsList[stylusId]=None 标记归属 InkCanvas），
                    // 实时笔锋模式与实时激光笔模式走手动采集，两者必须同步。
                    inkCanvas.EditingMode = (ShouldUseCustomWpfWetInkForTouch() || ShouldUseManualLaserStrokeCollection())
                        ? InkCanvasEditingMode.None
                        : InkCanvasEditingMode.Ink;
                }
                else
                {
                    LogHelper.WriteLogToFile("保持当前线擦模式");
                }
            }
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke
                || inkCanvas.EditingMode == InkCanvasEditingMode.Select)
            {
                SetCursorBasedOnEditingMode(inkCanvas);
                return;
            }

            inkCanvas.CaptureStylus();
            BlackboardUIGridForInkReplay.IsHitTestVisible = false;

            SetCursorBasedOnEditingMode(inkCanvas);

            var stylusId = e.StylusDevice.Id;
            if ((ShouldUseCustomWpfWetInkForTouch() || ShouldUseManualLaserStrokeCollection())
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
            {
                if (StrokeVisualList.TryGetValue(stylusId, out var staleVisual))
                    RealtimeInkFrameScheduler.Cancel(staleVisual);
                RemoveVisualCanvas(stylusId);
                StrokeVisualList.Remove(stylusId);
                SyncDirectCompositionLiveStrokes();
                VisualCanvasList.Remove(stylusId);
                TouchDownPointsList.Remove(stylusId);
                CleanupRealtimeBrushTipState(stylusId);

                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                inkCanvas.CaptureStylus();
                BlackboardUIGridForInkReplay.IsHitTestVisible = false;
                SetCursorBasedOnEditingMode(inkCanvas);

                var p = e.GetPosition(inkCanvas);
                _activeRealtimeStylusStrokeIds.Add(stylusId);
                BeginTouchInkInput();
                CancelPauseStraightenTimer(stylusId);
                InitializeRealtimeBrushTipState(stylusId, e);
                var sv = GetStrokeVisual(stylusId);
                RealtimeInkPerformanceMonitor.BeginStroke(sv, RealtimeInkInputKind.Stylus);
                if (sv.IsLaserStroke && ShouldUseWpfLaserSpringSmoothing())
                    BeginWpfLaserSpringStroke(sv, stylusId, p);
                else
                {
                    if (!sv.IsLaserStroke && ShouldUseCustomWpfRealtimeSmoothing())
                        StartWpfCustomRealtimeModeler(stylusId, p);
                    if (!TryAppendRealtimeVelocityBrushTipInterpolatedPoints(sv, stylusId, p))
                        AppendDirectTouchPoint(sv, stylusId, p, 0.5f);
                }
                RealtimeInkFrameScheduler.RequestRedraw(sv);
                _pauseStraightenInkModeStartPos = p;
                _pauseStraightenInkModeTracking = true;
                TouchDownPointsList[stylusId] = InkCanvasEditingMode.None;
                e.Handled = true;
                return;
            }

            InitializeRealtimeBrushTipState(e.StylusDevice.Id, e);
            CancelPauseStraightenTimer(e.StylusDevice.Id);
            _pauseStraightenInkModeStartPos = e.GetPosition(inkCanvas);
            _pauseStraightenInkModeTracking = true;
            TouchDownPointsList[e.StylusDevice.Id] = InkCanvasEditingMode.None;
        }

        /// <summary>
        /// 主窗口的手写笔抬起事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">手写笔事件参数</param>
        /// <remarks>
        /// 处理手写笔抬起事件，包括以下逻辑：
        /// 1. 如果当前处于图形绘制模式：
        ///    - 重置触摸状态
        ///    - 启用浮动栏和黑板UI网格的命中测试
        ///    - 对于双曲线等需要多步绘制的图形，根据当前步骤决定是进入下一步还是完成绘制
        ///    - 对于其他单步绘制的图形，直接完成绘制
        ///    - 直接返回
        /// 2. 否则，尝试获取并处理笔画：
        ///    - 获取笔画视觉对象的笔画
        ///    - 如果笔画不为空，将其添加到InkCanvas，移除视觉画布，并触发笔画收集事件
        ///    - 如果笔画为空，仅移除视觉画布
        /// 3. 清理相关资源：
        ///    - 从StrokeVisualList、VisualCanvasList和TouchDownPointsList中移除当前手写笔设备ID
        ///    - 如果列表为空，清除所有手写笔预览相关的Canvas并清空列表
        /// 4. 释放手写笔捕获
        /// 5. 启用浮动栏和黑板UI网格的命中测试
        /// 6. 根据编辑模式设置光标
        /// </remarks>
        private async void MainWindow_StylusUp(object sender, StylusEventArgs e)
        {
            if (ShouldSkipRawOwnedPenStylusEvent(e, isUp: true)) return;
            if (IsBoardRoamingMode)
            {
                return;
            }
            if (IsBoothPreviewPointerTool())
            {
                return;
            }
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select)
            {
                return;
            }
            if (IsTouchStylusDevice(e.StylusDevice))
            {
                return;
            }
            if (_canvasGestureOwnsTouchInput)
            {
                e.Handled = true;
                return;
            }

            var stylusId = e.StylusDevice.Id;
            if (_activeRealtimeStylusStrokeIds.Contains(stylusId))
            {
                StrokeVisual sv = null;
                bool committed = false;
                try
                {
                    sv = GetStrokeVisual(stylusId);
                    if (sv?.IsLaserStroke == true && _rawModelers.ContainsKey(stylusId))
                        FinishWpfLaserSpringStroke(sv, stylusId);
                    else if (_rawModelers.ContainsKey(stylusId))
                        FinishWpfCustomRealtimeModeler(sv, stylusId, -1f);
                    RealtimeInkFrameScheduler.Flush(sv);
                    var stroke = sv?.Stroke;
                    if (stroke != null)
                    {
                        if (!IsFixedWidthStroke(stroke)
                            && !stroke.ContainsPropertyData(Ink.WinRT.WinRTStrokeConverter.PauseStraightenedGuid)
                            && _realtimeBrushTipStates.TryGetValue(stylusId, out var rtStylusState))
                        {
                            rtStylusState.WidthEstimator?.ApplyTerminalTipTaper(stroke);
                        }
                        if (!stroke.ContainsPropertyData(RealtimeVelocityBrushTipAppliedGuid))
                            stroke.AddPropertyData(RealtimeVelocityBrushTipAppliedGuid, true);
                        if (IsLaserFadeCommitStroke(stroke))
                        {
                            ProcessCommittedStroke(stroke);
                        }
                        else if (_rawModelers.TryGetValue(stylusId, out var smoothingModeler))
                        {
                            var stylusPoints = e.GetStylusPoints(inkCanvas);
                            var samples = new List<StylusPoint>(
                                Math.Max(1, stylusPoints?.Count ?? 1));
                            if (stylusPoints != null && stylusPoints.Count > 0)
                            {
                                foreach (StylusPoint sp in stylusPoints)
                                    samples.Add(sp);
                            }
                            else
                            {
                                samples.Add(new StylusPoint(
                                    e.GetPosition(inkCanvas).X,
                                    e.GetPosition(inkCanvas).Y,
                                    0.5f));
                            }

                            if (smoothingModeler.HasRawPoint)
                            {
                                while (samples.Count > 0
                                       && AreTouchPointsEqual(samples[0].ToPoint(), smoothingModeler.LastRawPoint))
                                    samples.RemoveAt(0);
                            }

                            if (samples.Count > 0)
                            {
                                var previousTicks = smoothingModeler.LastInputTimestamp;
                                var currentTicks = Stopwatch.GetTimestamp();
                                var minElapsed = Math.Max(1L, (long)samples.Count);
                                var elapsed = previousTicks > 0
                                    ? Math.Max(minElapsed, currentTicks - previousTicks)
                                    : minElapsed;
                                var startTicks = previousTicks > 0
                                    ? previousTicks
                                    : currentTicks - elapsed;
                                for (int i = 0; i < samples.Count; i++)
                                {
                                    var sampleTicks = startTicks
                                                      + (long)(elapsed * ((i + 1d) / samples.Count));
                                    AppendWpfCustomSmoothedSample(
                                        sv,
                                        stylusId,
                                        samples[i].ToPoint(),
                                        samples[i].PressureFactor,
                                        sampleTicks);
                                }
                                RealtimeInkFrameScheduler.RequestRedraw(sv);
                            }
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
                    LogHelper.WriteLogToFile($"MainWindow_StylusUp 实时笔锋出错: {ex}", LogHelper.LogType.Error);
                    Label.Content = ex.ToString();
                }
                finally
                {
                    RealtimeInkFrameScheduler.Cancel(sv);
                    if (committed)
                        RetireVisualCanvasAfterCommit(stylusId);
                    else
                        RemoveVisualCanvas(stylusId);
                    StrokeVisualList.Remove(stylusId);
                    SyncDirectCompositionLiveStrokes();
                    VisualCanvasList.Remove(stylusId);
                    TouchDownPointsList.Remove(stylusId);
                    CleanupRealtimeBrushTipState(stylusId);
                    _rawModelers.Remove(stylusId);
                    CancelPauseStraightenTimer(stylusId);
                    CancelPauseStraightenTimer(-200001);
                    _pauseStraightenInkModeTracking = false;
                    _activeRealtimeStylusStrokeIds.Remove(stylusId);
                    RealtimeInkPerformanceMonitor.EndStroke(sv);
                    EndTouchInkInputIfIdle();
                    inkCanvas.ReleaseStylusCapture();
                    ViewboxFloatingBar.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                    SetCursorBasedOnEditingMode(inkCanvas);
                    e.Handled = true;
                }
                return;
            }

            if (drawingShapeMode != 0)
            {
                // 长按几何菜单收起后笔尖未抬起直接移到画布再抬笔时，从未走过 MainWindow_StylusDown，
                // 不允许误触发几何收尾或推进长方体/双曲线步骤。
                bool wasActiveStylusShape = isTouchDown && _activeShapeStylusId == e.StylusDevice.Id;
                if (!wasActiveStylusShape)
                    return;

                // 重置触摸状态
                isTouchDown = false;
                _activeShapeStylusId = -1;
                inkCanvas.ReleaseStylusCapture();
                ViewboxFloatingBar.IsHitTestVisible = true;
                BlackboardUIGridForInkReplay.IsHitTestVisible = true;

                // 对于双曲线等需要多步绘制的图形，手写笔抬起时应该进入下一步
                if (drawingShapeMode == 24 || drawingShapeMode == 25)
                {
                    if (drawMultiStepShapeCurrentStep == 0)
                    {
                        // 第一笔完成，进入第二笔
                        drawMultiStepShapeCurrentStep = 1;
                    }
                    else
                    {
                        // 第二笔完成，完成绘制
                        InvokeSyntheticShapeMouseUp();
                    }
                }
                else
                {
                    // 其他单步绘制的图形，手写笔抬起时完成绘制
                    InvokeSyntheticShapeMouseUp();
                }

                return;
            }

            bool committedStroke = false;
            try
            {
                var strokeVisual = GetStrokeVisual(e.StylusDevice.Id);
                RealtimeInkFrameScheduler.Flush(strokeVisual);
                var stroke = strokeVisual.Stroke;

                if (stroke != null)
                {
                    committedStroke = true;
                    _gpuInkHost?.BeginBatchUpdate();
                    try
                    {
                        inkCanvas.Strokes.Add(stroke);
                        inkCanvas_StrokeCollected(inkCanvas,
                            new InkCanvasStrokeCollectedEventArgs(stroke));
                    }
                    finally
                    {
                        _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                    }
                    if (!IsGpuInkActive)
                        await Task.Delay(5);
                    RetireVisualCanvasAfterCommit(e.StylusDevice.Id);
                }
                else
                {
                    if (!IsGpuInkActive)
                        await Task.Delay(5);
                    RemoveVisualCanvas(e.StylusDevice.Id);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"MainWindow_StylusUp 出错: {ex}", LogHelper.LogType.Error);
                Label.Content = ex.ToString();
            }

            try
            {
                if (StrokeVisualList.TryGetValue(e.StylusDevice.Id, out var strokeVisual))
                {
                    RealtimeInkFrameScheduler.Cancel(strokeVisual);
                    strokeVisual.ClearPrediction();
                    if (!committedStroke || !InkLiveRender.Enabled)
                        InkLiveRender.ClearStroke(strokeVisual);
                }
                StrokeVisualList.Remove(e.StylusDevice.Id);
                SyncDirectCompositionLiveStrokes();
                VisualCanvasList.Remove(e.StylusDevice.Id);
                TouchDownPointsList.Remove(e.StylusDevice.Id);
                CleanupRealtimeBrushTipState(e.StylusDevice.Id);
                CancelPauseStraightenTimer(e.StylusDevice.Id);
                CancelPauseStraightenTimer(-200001);
                _pauseStraightenInkModeTracking = false;
                if (StrokeVisualList.Count == 0 || VisualCanvasList.Count == 0 || TouchDownPointsList.Count == 0)
                {
                    // 只清除手写笔预览相关的Canvas，不清除所有子元素
                    foreach (var canvas in VisualCanvasList.Values.ToList())
                        RemoveVisualCanvas(canvas);
                    foreach (var pendingStrokeVisual in StrokeVisualList.Values.ToList())
                    {
                        RealtimeInkFrameScheduler.Cancel(pendingStrokeVisual);
                        pendingStrokeVisual.ClearPrediction();
                        InkLiveRender.ClearStroke(pendingStrokeVisual);
                    }
                    StrokeVisualList.Clear();
                    SyncDirectCompositionLiveStrokes();
                    VisualCanvasList.Clear();
                    TouchDownPointsList.Clear();
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            inkCanvas.ReleaseStylusCapture();
            ViewboxFloatingBar.IsHitTestVisible = true;
            BlackboardUIGridForInkReplay.IsHitTestVisible = true;
            SetCursorBasedOnEditingMode(inkCanvas);
        }

        /// <summary>
        /// 主窗口的手写笔移动事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">手写笔事件参数</param>
        /// <remarks>
        /// 处理手写笔移动事件，包括以下逻辑：
        /// 1. 如果当前处于图形绘制模式且触摸状态为按下：
        ///    - 获取手写笔在InkCanvas上的位置
        ///    - 调用MouseTouchMove方法处理移动
        ///    - 直接返回
        /// 2. 如果触摸按下点的编辑模式不是None，则直接返回
        /// 3. 尝试检查手写笔按钮状态，如果第二个按钮被按下，则直接返回
        /// 4. 否则，获取笔画视觉对象，添加手写笔点，并重新绘制
        /// 5. 捕获并忽略所有异常
        /// </remarks>
        private void MainWindow_StylusMove(object sender, StylusEventArgs e)
        {
            if (ShouldSkipRawOwnedPenStylusEvent(e, isUp: false)) return;
            NoteDebugStylus(e);
            if (IsBoardRoamingMode) return;
            if (IsBoothPreviewPointerTool()) return;
            try
            {
                if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select) return;
            if (IsTouchStylusDevice(e.StylusDevice))
                    return;
                if (_canvasGestureOwnsTouchInput)
                {
                    e.Handled = true;
                    return;
                }

                if (drawingShapeMode != 0)
                {
                    if (isTouchDown && _activeShapeStylusId == e.StylusDevice.Id)
                    {
                        Point stylusPoint = e.GetPosition(inkCanvas);
                        MouseTouchMove(stylusPoint);
                    }
                    return;
                }

                // 笔触点仅写入轻量坐标快照，由独立采样计时器统一驱动提示，不在这里做布局。
                FeedEdgeExpandHintExternalSample(e.GetPosition(inkCanvas));

                var stylusId = e.StylusDevice.Id;
                if (_activeRealtimeStylusStrokeIds.Contains(stylusId))
                {
                    try
                    {
                        var sv = GetStrokeVisual(stylusId);
                        if (sv.IsLaserStroke && _rawModelers.TryGetValue(stylusId, out var laserModeler))
                        {
                            var stylusPoints = e.GetStylusPoints(inkCanvas);
                            var samples = new List<Point>(Math.Max(1, stylusPoints?.Count ?? 1));
                            if (stylusPoints != null && stylusPoints.Count > 0)
                            {
                                foreach (StylusPoint sp in stylusPoints)
                                    samples.Add(sp.ToPoint());
                            }
                            else
                            {
                                samples.Add(e.GetPosition(inkCanvas));
                            }
                            if (laserModeler.HasRawPoint)
                            {
                                while (samples.Count > 0 && AreTouchPointsEqual(samples[0], laserModeler.LastRawPoint))
                                    samples.RemoveAt(0);
                            }
                            if (samples.Count > 0)
                            {
                                var previousTicks = laserModeler.LastInputTimestamp;
                                var currentTicks = Stopwatch.GetTimestamp();
                                var minElapsed = Math.Max(1L, (long)samples.Count);
                                var elapsed = previousTicks > 0
                                    ? Math.Max(minElapsed, currentTicks - previousTicks)
                                    : minElapsed;
                                var startTicks = previousTicks > 0
                                    ? previousTicks
                                    : currentTicks - elapsed;
                                for (int i = 0; i < samples.Count; i++)
                                {
                                    var sampleTicks = startTicks + (long)(elapsed * ((i + 1d) / samples.Count));
                                    AppendWpfLaserSpringPoint(sv, stylusId, samples[i], sampleTicks);
                                }
                                RealtimeInkFrameScheduler.RequestRedraw(sv);
                            }
                        }
                        else
                        {
                            var p = e.GetPosition(inkCanvas);
                            if (TryAppendRealtimeVelocityBrushTipInterpolatedPoints(sv, stylusId, p))
                            {
                                RealtimeInkFrameScheduler.RequestRedraw(sv);
                            }
                            else if (sv.IsLaserStroke)
                            {
                                sv.Add(new StylusPoint(p.X, p.Y, 0.5f));
                                RealtimeInkFrameScheduler.RequestRedraw(sv);
                            }
                        }
                        ResetPauseStraightenTimer(stylusId);
                        e.Handled = true;
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(ex);
                    }
                    return;
                }

                if (GetTouchDownPointsList(e.StylusDevice.Id) != InkCanvasEditingMode.None)
                {
                    // Regular Ink mode — InkCanvas builds the stroke internally.
                    // Track position for pause-straighten.
                    if (inkCanvas.EditingMode == InkCanvasEditingMode.Ink && drawingShapeMode == 0)
                        ResetPauseStraightenTimerInkMode(e.GetPosition(inkCanvas));
                    return;
                }
                try
                {
                    if (e.StylusDevice.StylusButtons[1].StylusButtonState == StylusButtonState.Down) return;
                }
                catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }


                var strokeVisual = GetStrokeVisual(e.StylusDevice.Id);
                var isHandledByRealtime = TryAppendRealtimeVelocityBrushTipPoints(strokeVisual, e);
                if (!isHandledByRealtime)
                {
                    var stylusPointCollection = e.GetStylusPoints(this);
                    foreach (var stylusPoint in stylusPointCollection)
                        strokeVisual.Add(new StylusPoint(stylusPoint.X, stylusPoint.Y, stylusPoint.PressureFactor));
                }

                ResetPauseStraightenTimer(e.StylusDevice.Id);

                RealtimeInkFrameScheduler.RequestRedraw(strokeVisual);
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        /// <summary>
        /// 获取笔画视觉对象方法
        /// </summary>
        /// <param name="id">设备ID</param>
        /// <returns>返回笔画视觉对象</returns>
        /// <remarks>
        /// 根据设备ID获取笔画视觉对象，如果不存在则创建新的：
        /// 1. 尝试从StrokeVisualList中获取笔画视觉对象
        /// 2. 如果不存在，创建新的StrokeVisual实例，使用InkCanvas的默认绘制属性的克隆
        /// 3. 将新的笔画视觉对象添加到StrokeVisualList
        /// 4. 创建新的VisualCanvas实例，将其设置为笔画视觉对象的视觉画布
        /// 5. 将新的视觉画布添加到VisualCanvasList和InkCanvas的子元素中
        /// 6. 返回笔画视觉对象
        /// </remarks>
        private StrokeVisual GetStrokeVisual(int id)
        {
            if (StrokeVisualList.TryGetValue(id, out var visual)) return visual;

            var drawingAttributes = inkCanvas.DefaultDrawingAttributes.Clone();
            bool isLiveLaser = penType == 2
                && Settings?.Canvas?.EnableInkFade == true
                && drawingShapeMode == 0;
            bool isFixedWidthTool = IsFixedWidthInkToolActive(drawingAttributes);
            // 触摸提升成 Stylus 时，WPF 有时会把 IgnorePressure 置为 true，
            // 导致自绘墨迹的笔宽完全不随压感变化（表现就是"粗细一成不变"）。
            // 荧光笔和激光笔始终固定笔宽；普通笔按用户压力设置决定。
            drawingAttributes.IgnorePressure = isFixedWidthTool
                || isLiveLaser
                || Settings?.Canvas?.DisablePressure == true
                || (Settings?.Canvas?.PointerBrushTipMode == 1 && Settings?.Canvas?.PenPressureWidthMode == 2);

            bool suppressForDcomp = !isLiveLaser && IsDirectCompositionLiveOverlayCandidate;
            var strokeVisual = new StrokeVisual(drawingAttributes)
            {
                IsLaserStroke = isLiveLaser,
                SuppressVisualRendering = suppressForDcomp
            };
            strokeVisual.Redrawn += OnStrokeVisualRedrawn;
            StrokeVisualList[id] = strokeVisual;
            var visualCanvas = new VisualCanvas();
            strokeVisual.SetVisualCanvas(visualCanvas);
            VisualCanvasList[id] = visualCanvas;
            AttachVisualCanvas(visualCanvas);

            return strokeVisual;
        }

        /// <summary>
        /// 把实时墨迹画布挂到独立覆盖层（InkCanvas 之上），不再塞进 inkCanvas.Children。
        /// 覆盖层缺失时退回旧行为，保证极端初始化顺序下也能工作。
        /// </summary>
        private void AttachVisualCanvas(VisualCanvas canvas)
        {
            if (canvas == null) return;
            if (RealtimeInkLayer != null) RealtimeInkLayer.Children.Add(canvas);
            else inkCanvas.Children.Add(canvas);
        }

        /// <summary>从覆盖层移除一个实时墨迹画布（不依赖它当前挂在哪个父级下）。</summary>
        private void RemoveVisualCanvas(VisualCanvas canvas)
        {
            if (canvas == null) return;
            if (RealtimeInkLayer != null && RealtimeInkLayer.Children.Contains(canvas))
                RealtimeInkLayer.Children.Remove(canvas);
            else if (inkCanvas.Children.Contains(canvas))
                inkCanvas.Children.Remove(canvas);
        }

        private void RemoveVisualCanvas(int id)
        {
            if (VisualCanvasList.TryGetValue(id, out var canvas))
                RemoveVisualCanvas(canvas);
            // 提交后墨迹由主窗口负责显示，墨水线程上的实时副本要移除避免重影；
            // 但清屏在墨水线程上是立即生效的，早于主窗口下一次出帧就会闪一帧空白，
            // 所以延后到主线程出过画面之后再清。
            if (StrokeVisualList.TryGetValue(id, out var strokeVisual))
            {
                strokeVisual.ClearPrediction();
                if (strokeVisual.IsLaserStroke)
                    _inkFadeManager?.CancelLiveLaserStroke(strokeVisual.Stroke);
                bool isTranslucent = strokeVisual.Stroke?.DrawingAttributes.IsHighlighter == true
                    || (strokeVisual.Stroke?.DrawingAttributes.Color.A ?? 255) < 255;
                if (InkLiveRender.Enabled && !_dcompLiveInkWpfSuppressed)
                    InkLiveRender.ClearStrokeDeferred(strokeVisual, isTranslucent);
                else InkLiveRender.ClearStroke(strokeVisual);
            }
        }

        private void FlushRetiringVisualCanvases()
        {
            if (_retiringVisualCanvases.Count == 0) return;
            foreach (var canvas in _retiringVisualCanvases.ToArray())
                RemoveVisualCanvas(canvas);
            _retiringVisualCanvases.Clear();
        }

        private void RetireVisualCanvasAfterCommit(int id)
        {
            StrokeVisualList.TryGetValue(id, out var strokeVisual);
            bool isTranslucent = strokeVisual?.Stroke?.DrawingAttributes.IsHighlighter == true
                || (strokeVisual?.Stroke?.DrawingAttributes.Color.A ?? 255) < 255;

            if (VisualCanvasList.TryGetValue(id, out var canvas))
                RemoveVisualCanvasDeferredForCommit(canvas, isTranslucent);

            if (strokeVisual != null)
            {
                strokeVisual.ClearPrediction();
                if (strokeVisual.IsLaserStroke)
                    _inkFadeManager?.CancelLiveLaserStroke(strokeVisual.Stroke);
                if (InkLiveRender.Enabled && !_dcompLiveInkWpfSuppressed)
                    InkLiveRender.ClearStrokeDeferred(strokeVisual, isTranslucent);
                else InkLiveRender.ClearStroke(strokeVisual);
            }
        }

        /// <summary>
        /// Keeps opaque wet ink visible for 2 WPF render frames after GPU dry ink is flushed so
        /// D3DImage has finished scanning out to DWM before the wet VisualCanvas is detached.
        /// Translucent/highlighter strokes still detach immediately to avoid double-alpha darkening.
        /// </summary>
        private void RemoveVisualCanvasDeferredForCommit(VisualCanvas canvas, bool isTranslucent)
        {
            if (canvas == null) return;
            if (isTranslucent || !IsGpuInkActive || _dcompLiveInkWpfSuppressed)
            {
                RemoveVisualCanvas(canvas);
                return;
            }

            var dispatcher = Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                RemoveVisualCanvas(canvas);
                return;
            }

            if (!_retiringVisualCanvases.Add(canvas))
                return;

            const int targetRenderTicks = 3;
            const double minElapsedMs = 40.0;
            long startTimestamp = System.Diagnostics.Stopwatch.GetTimestamp();
            TimeSpan lastRenderingTime = TimeSpan.MinValue;
            int frames = 0;
            EventHandler onRendering = null;
            bool finished = false;
            DispatcherTimer fallback = null;

            Action finish = () =>
            {
                if (finished) return;
                finished = true;
                if (onRendering != null) CompositionTarget.Rendering -= onRendering;
                if (fallback != null) fallback.Stop();

                if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                {
                    if (_retiringVisualCanvases.Remove(canvas))
                        RemoveVisualCanvas(canvas);
                }
                else
                {
                    dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_retiringVisualCanvases.Remove(canvas))
                            RemoveVisualCanvas(canvas);
                    }), DispatcherPriority.Loaded);
                }
            };

            onRendering = (s, e) =>
            {
                TimeSpan renderingTime = e is RenderingEventArgs rea ? rea.RenderingTime : TimeSpan.MinValue;
                if (InkLiveRender.ShouldCompleteDeferredClear(
                    renderingTime,
                    ref lastRenderingTime,
                    ref frames,
                    targetRenderTicks,
                    startTimestamp,
                    System.Diagnostics.Stopwatch.GetTimestamp(),
                    minElapsedMs))
                {
                    finish();
                }
            };
            CompositionTarget.Rendering += onRendering;

            fallback = new DispatcherTimer(TimeSpan.FromMilliseconds(160), DispatcherPriority.Background,
                (s, e) => finish(), dispatcher);
            fallback.Start();
        }

        /// <summary>
        /// 获取视觉画布方法
        /// </summary>
        /// <param name="id">设备ID</param>
        /// <returns>返回视觉画布对象，如果不存在则返回null</returns>
        /// <remarks>
        /// 根据设备ID从VisualCanvasList中获取视觉画布对象
        /// </remarks>
        private VisualCanvas GetVisualCanvas(int id)
        {
            return VisualCanvasList.TryGetValue(id, out var visualCanvas) ? visualCanvas : null;
        }

        private void ResetPauseStraightenTimer(int stylusId)
        {
            if (!Settings.Canvas.PauseStraightenLine) return;
            Debug.WriteLine($"ResetPauseStraightenTimer: id={stylusId}");
            if (_pauseStraightenTimers.TryGetValue(stylusId, out var existing))
            {
                existing.Stop();
                existing.Interval = TimeSpan.FromMilliseconds(Settings.Canvas.PauseStraightenDelay);
                existing.Start();
                return;
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Settings.Canvas.PauseStraightenDelay) };
            var capturedId = stylusId;
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                _pauseStraightenTimers.Remove(capturedId);
                Debug.WriteLine($"PauseStraightenTimer fired: id={capturedId}");
                TryPauseStraighten(capturedId);
            };
            _pauseStraightenTimers[stylusId] = timer;
            timer.Start();
        }

        private void ResetPauseStraightenTimerInkMode(Point currentPos)
        {
            if (!Settings.Canvas.PauseStraightenLine) return;
            const int inkModeId = -200001;
            _pauseStraightenInkModeLastPos = currentPos;
            if (_pauseStraightenTimers.TryGetValue(inkModeId, out var existing))
            {
                existing.Stop();
                existing.Interval = TimeSpan.FromMilliseconds(Settings.Canvas.PauseStraightenDelay);
                existing.Start();
                return;
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(Settings.Canvas.PauseStraightenDelay) };
            timer.Tick += (s, e) =>
            {
                timer.Stop();
                _pauseStraightenTimers.Remove(inkModeId);
                TryPauseStraightenInkMode();
            };
            _pauseStraightenTimers[inkModeId] = timer;
            timer.Start();
        }

        private Point _pauseStraightenInkModeLastPos;
        private Point _pauseStraightenInkModeStartPos;
        private bool _pauseStraightenInkModeTracking;

        private void TryPauseStraightenInkMode()
        {
            if (!Settings.Canvas.PauseStraightenLine) return;
            if (!_pauseStraightenInkModeTracking) return;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.Ink) return;
            if (drawingShapeMode != 0) return;

            var start = _pauseStraightenInkModeStartPos;
            var end = _pauseStraightenInkModeLastPos;
            double lineLength = GetDistance(start, end);
            if (lineLength < 2) return;

            // Commit current stroke by briefly switching mode
            inkCanvas.EditingMode = InkCanvasEditingMode.None;
            inkCanvas.EditingMode = InkCanvasEditingMode.Ink;

            // The just-committed stroke should now be last in inkCanvas.Strokes
            if (inkCanvas.Strokes.Count == 0) return;
            var stroke = inkCanvas.Strokes[inkCanvas.Strokes.Count - 1];
            if (stroke.StylusPoints.Count < 2) return;

            var newPoints = new StylusPointCollection();
            newPoints.Add(new StylusPoint(start.X, start.Y, 0.5f));
            if (lineLength > 100)
            {
                newPoints.Add(new StylusPoint(start.X + (end.X - start.X) / 3.0, start.Y + (end.Y - start.Y) / 3.0, 0.5f));
                newPoints.Add(new StylusPoint(start.X + (end.X - start.X) * 2.0 / 3.0, start.Y + (end.Y - start.Y) * 2.0 / 3.0, 0.5f));
            }
            newPoints.Add(new StylusPoint(end.X, end.Y, 0.5f));
            stroke.StylusPoints = newPoints;

            _pauseStraightenInkModeTracking = false;
        }

        private void CancelPauseStraightenTimer(int stylusId)
        {
            if (_pauseStraightenTimers.TryGetValue(stylusId, out var timer))
            {
                timer.Stop();
                _pauseStraightenTimers.Remove(stylusId);
            }
        }

        private void TryPauseStraighten(int stylusId)
        {
            if (!Settings.Canvas.PauseStraightenLine) { Debug.WriteLine("PauseStraighten: disabled"); return; }
            var strokeVisual = StrokeVisualList.TryGetValue(stylusId, out var sv) ? sv : null;
            if (strokeVisual?.Stroke == null) { Debug.WriteLine($"PauseStraighten: no stroke for id={stylusId}"); return; }
            var stroke = strokeVisual.Stroke;
            Debug.WriteLine($"PauseStraighten: points={stroke.StylusPoints.Count}");
            if (stroke.StylusPoints.Count < 2) return;

            var start = stroke.StylusPoints[0].ToPoint();
            var end = stroke.StylusPoints[stroke.StylusPoints.Count - 1].ToPoint();
            double lineLength = GetDistance(start, end);
            Debug.WriteLine($"PauseStraighten: length={lineLength:F1}, STRAIGHTENING!");

            var newPoints = new StylusPointCollection();
            newPoints.Add(new StylusPoint(start.X, start.Y, 0.5f));
            if (lineLength > 100)
            {
                newPoints.Add(new StylusPoint(start.X + (end.X - start.X) / 3.0, start.Y + (end.Y - start.Y) / 3.0, 0.5f));
                newPoints.Add(new StylusPoint(start.X + (end.X - start.X) * 2.0 / 3.0, start.Y + (end.Y - start.Y) * 2.0 / 3.0, 0.5f));
            }
            newPoints.Add(new StylusPoint(end.X, end.Y, 0.5f));
            stroke.StylusPoints = newPoints;
            RealtimeInkFrameScheduler.Flush(strokeVisual, true);
        }

        /// <summary>
        /// 获取触摸按下点的编辑模式方法
        /// </summary>
        /// <param name="id">设备ID</param>
        /// <returns>返回触摸按下点的编辑模式，如果不存在则返回InkCanvas的当前编辑模式</returns>
        /// <remarks>
        /// 根据设备ID从TouchDownPointsList中获取触摸按下点的编辑模式
        /// </remarks>
        private InkCanvasEditingMode GetTouchDownPointsList(int id)
        {
            return TouchDownPointsList.TryGetValue(id, out var inkCanvasEditingMode) ? inkCanvasEditingMode : inkCanvas.EditingMode;
        }

        /// <summary>
        /// 触摸按下点的编辑模式字典，键为设备ID，值为编辑模式
        /// </summary>
        private Dictionary<int, InkCanvasEditingMode> TouchDownPointsList { get; } =
            new Dictionary<int, InkCanvasEditingMode>();

        /// <summary>
        /// 笔画视觉对象字典，键为设备ID，值为笔画视觉对象
        /// </summary>
        private Dictionary<int, StrokeVisual> StrokeVisualList { get; } = new Dictionary<int, StrokeVisual>();
        /// <summary>
        /// 视觉画布字典，键为设备ID，值为视觉画布对象
        /// </summary>
        private Dictionary<int, VisualCanvas> VisualCanvasList { get; } = new Dictionary<int, VisualCanvas>();

        #endregion




        private Point iniP = new Point(0, 0);

        /// <summary>
        /// 主网格的触摸按下事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">触摸事件参数</param>
        /// <remarks>
        /// 处理主网格的触摸按下事件，包括以下逻辑：
        /// 1. 检查触摸是否发生在浮动栏区域，如果是则允许事件传播到浮动栏按钮并返回
        /// 2. 根据编辑模式设置光标
        /// 3. 捕获触摸输入
        /// 4. 如果当前处于点擦模式，则直接返回
        /// 5. 如果当前处于图形绘制模式：
        ///    - 设置编辑模式为None
        ///    - 设置触摸状态为按下
        ///    - 禁用浮动栏和黑板UI网格的命中测试
        ///    - 设置起始点坐标
        ///    - 直接返回
        /// 6. 如果当前处于选择模式、墨水模式或线擦模式，则直接返回
        /// 7. 如果当前不是橡皮擦模式，则设置编辑模式为Ink
        /// </remarks>
        private void Main_Grid_TouchDown(object sender, TouchEventArgs e)
        {
            if (IsWpfTouchSuppressedForRawInputStack(e, false)) return;

            if (IsBoardRoamingMode) return;
            if (_canvasGestureOwnsTouchInput || _activeRealtimeTouchStrokeIds.Contains(e.TouchDevice.Id)
                || _activeTouchStrokeIds.Contains(e.TouchDevice.Id))
            {
                e.Handled = true;
                return;
            }

            // 视频展台特殊模式：不在此处切换 EditingMode，
            // PreviewTouchDown 已临时切到 None 抑制 InkCanvas 框选/绘制；
            // 这里再切会覆盖 None → Ink，导致特殊模式下仍画出墨迹（Q7 真正根因）。
            if (_isVideoPresenterSpecialMode)
            {
                return;
            }

            // 触摸能到达主窗口，说明没有落在工具栏可视像素上（分层窗口 alpha=0 才穿透），
            // 直接交给画布；不再用工具栏矩形包围盒拦截，避免空白区不落墨。
            if (inkCanvas?.EditingMode == InkCanvasEditingMode.Select) return;

            if (TryHandleSelectionCanvasTouchDown(e)) return;

            if (IsCurrentPageFrozen)
            {
                TryBlockFrozenPageMutation("修改冻结页面");
                e.Handled = true;
                return;
            }

            SetCursorBasedOnEditingMode(inkCanvas);
            inkCanvas.CaptureTouch(e.TouchDevice);

            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
            {
                return;
            }
            if (drawingShapeMode != 0)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                if (CanDrawShapesWithMultipleTouches()) return;
                if (dec.Count <= 1)
                {
                    if (!dec.Contains(e.TouchDevice.Id)) dec.Add(e.TouchDevice.Id);
                    // 设置触摸状态，类似鼠标事件处理
                    isTouchDown = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = false;

                    // 设置起始点
                    if (NeedUpdateIniP()) iniP = e.GetTouchPoint(inkCanvas).Position;
                }

                return;
            }
            if (inkCanvas.EditingMode == InkCanvasEditingMode.Select)
            {
                return;
            }
            if (inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
            {
                return;
            }
            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
            {
                return;
            }
            if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke)
            {
                inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
            }
        }

        private PalmEraserPolicy BuildPalmEraserPolicy()
        {
            var canvas = Settings.Canvas;
            var advanced = Settings.Advanced;
            var isNib = Settings.Startup.IsEnableNibMode;
            double thresholdFactor = isNib
                ? advanced.NibModeBoundsWidthThresholdValue
                : advanced.FingerModeBoundsWidthThresholdValue;
            double baseThreshold = BoundsWidth * thresholdFactor;
            double thresholdWidth = ResolvePalmThresholdWidth();

            return new PalmEraserPolicy(
                enabled: canvas.EnablePalmEraser,
                isActive: isPalmEraserActive,
                isQuadIr: advanced.IsQuadIR,
                isSpecialScreen: advanced.IsSpecialScreen,
                boundsWidthDip: BoundsWidth,
                thresholdFactor: thresholdFactor,
                // PalmEraserPolicy 内部按 bounds × factor × multiplier 计算阈值；
                // 这里把直接阈值换算成对应倍数，灵敏度选项已移除。
                sensitivityMultiplier: baseThreshold > 0 ? thresholdWidth / baseThreshold : 0,
                eraserSizeFactor: isNib
                    ? advanced.NibModeBoundsWidthEraserSize
                    : advanced.FingerModeBoundsWidthEraserSize,
                touchMultiplier: advanced.TouchMultiplier,
                maximumEraserWidthDip: EraserSizeCalculator.GetMaximumPresetWidthDip(
                    isEraserCircleShape));
        }

        /// <summary>
        /// InkCanvas的预览触摸按下事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">触摸事件参数</param>
        /// <remarks>
        /// 处理InkCanvas的预览触摸按下事件，包括以下逻辑：
        /// 1. 捕获触摸输入
        /// 2. 禁用浮动栏和黑板UI网格的命中测试
        /// 3. 将触摸设备ID添加到dec列表中
        /// 4. 当只有一个触摸设备时：
        ///    - 记录中心点坐标
        ///    - 记录第一根手指点击时的StrokeCollection
        /// 5. 当有两个或以上触摸设备，或者处于单指拖动模式，或者禁用了双指手势时：
        ///    - 如果处于多点触控模式或禁用了双指手势，则直接返回
        ///    - 如果当前编辑模式为None或Select，则直接返回
        ///    - 记录当前的编辑模式
        ///    - 设置编辑模式为None，关闭画笔功能
        /// </remarks>
        private void InkCanvas_PreviewTouchDown(object sender, TouchEventArgs e)
        {
            // 共享输入栈接管画布书写：不设 e.Handled，保留双指 Manipulation 的提升。
            if (TrySuppressWpfTouchDownForRawInputStack(e)) return;

            if (IsBoardRoamingMode)
            {
                e.Handled = true;
                BeginBoardRoamingContact(e.TouchDevice.Id, e.GetTouchPoint(inkCanvas).Position);
                inkCanvas.CaptureTouch(e.TouchDevice);
                BlackboardUIGridForInkReplay.IsHitTestVisible = false;
                return;
            }

            // 浮动工具栏是独立窗口，触摸能落到 InkCanvas 就说明不在工具栏可视像素上。
            // 视频展台特殊模式：
            //   - 几何图形绘制：走图形起点初始化，图形不受展台预览手势影响
            //   - 多指书写开启且可书写：落到通用手写采集路径，每个触点独立成笔（双指同时写字）
            //   - 其余情况：单指让 InkCanvas/原生湿墨正常画墨迹；选择/橡皮擦模式临时切 None 抑制框选；
            //     双指（第二指落下）交给预览平移/缩放，此时取消第一指正在画的未提交墨迹
            // 注意：不能用 e.Handled = true —— 这样会同时阻断 Manipulation 事件的提升，
            //      导致 VideoPresenterSpecialMode_ManipulationDelta 永远收不到事件（Q7 根因）。
            // 仍维护 dec，保证 InkCanvas_PreviewTouchUp 中的 dec.Remove 配对。
            if (_isVideoPresenterSpecialMode)
            {
                // 展台：触点按下先无条件记账，后续一切判定都用它作为"几根手指"的依据
                _boothDownTouchIds.Add(e.TouchDevice.Id);

                // 几何图形绘制：与普通模式一致，走图形起点初始化（图形不受展台预览手势影响）
                if (drawingShapeMode != 0)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    SetCursorBasedOnEditingMode(inkCanvas);
                    inkCanvas.CaptureTouch(e.TouchDevice);
                    BlackboardUIGridForInkReplay.IsHitTestVisible = false;
                    isTouchDown = true;

                    if (dec.Count == 0)
                    {
                        var inkTouchPoint = e.GetTouchPoint(inkCanvas);
                        if (drawingShapeMode == 24 || drawingShapeMode == 25)
                        {
                            if (drawMultiStepShapeCurrentStep == 0)
                                iniP = inkTouchPoint.Position;
                        }
                        else
                        {
                            iniP = inkTouchPoint.Position;
                        }
                        lastTouchDownStrokeCollection = inkCanvas.Strokes.Clone();
                    }
                    dec.Add(e.TouchDevice.Id);
                    return;
                }

                // 漫游/双指缩放直接走触点状态机，抬起一指再按回可无缝继续缩放，不依赖 WPF Manipulation 会话。
                var boothContainer = VideoPresenterSpecialModeContainer ?? (IInputElement)inkCanvas;
                bool boothDirectHandled = BeginBoothDirectTouchContact(
                    e.TouchDevice.Id, e.GetTouchPoint(boothContainer).Position);
                if (boothDirectHandled)
                {
                    dec.Add(e.TouchDevice.Id);
                    inkCanvas?.CaptureTouch(e.TouchDevice);
                    if (BlackboardUIGridForInkReplay != null)
                        BlackboardUIGridForInkReplay.IsHitTestVisible = false;
                    e.Handled = true;
                    return;
                }

                // 多指书写开启且当前是可书写模式：与普通模式一致，落到下方的通用手写采集路径，
                // 由通用逻辑为每个触点建立独立 StrokeVisual（双指同时写字），双指不再接管预览手势。
                var boothTool = ResolveLogicalInkTool();

                // 只有 WPF 笔工具才允许在手指抬起后的异常 None 状态上自动恢复 Ink；
                // 漫游与套索的 None/Select 是预期状态，恢复成 Ink 就会直接写出墨迹。
                if (dec.Count == 0 && boothTool == LogicalInkTool.Pen && inkCanvas != null
                    && inkCanvas.EditingMode == InkCanvasEditingMode.None && drawingShapeMode == 0
                    && !_isBoothMouseDragging)
                {
                    RestoreBoothInkEditingMode("touch-down-autofix");
                }

                // 此分支不 return，也不设 e.Handled（否则会阻断 Manipulation 提升）。
                bool boothCollectTouchInk = MultiTouchWritingEnabled
                    && boothTool == LogicalInkTool.Pen
                    && !RawBoothWpfInkMustStayNone
                    && !IsWinRTInkPipelineAvailable
                    && inkCanvas != null
                    && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                    && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                    && inkCanvas.EditingMode != InkCanvasEditingMode.Select;

                if (!boothCollectTouchInk)
                {
                    bool isSecondFinger = dec.Count >= 1;
                    dec.Add(e.TouchDevice.Id);

                    if (isSecondFinger)
                    {
                        // 第二指落下 = 双指手势开始：临时切 None，让 WPF 内置 Ink（legacy 湿墨 EditingMode==Ink）
                        // 不再把第二指当新墨迹；仅在第一次进双指时保存用户模式，PreviewTouchUp 在所有手指抬起后恢复
                        if (inkCanvas != null
                            && inkCanvas.EditingMode != InkCanvasEditingMode.None
                            && !_boothTouchSavedInkEditingMode.HasValue)
                        {
                            _boothTouchSavedInkEditingMode = inkCanvas.EditingMode;
                        }
                        if (inkCanvas != null && inkCanvas.EditingMode != InkCanvasEditingMode.None)
                        {
                            inkCanvas.EditingMode = InkCanvasEditingMode.None;
                        }
                        if (inkCanvas != null)
                        {
                            // 第二指落下立即恢复 Manipulation，确保双指手势能准时接管平移与缩放，墨迹正常跟随
                            inkCanvas.IsManipulationEnabled = true;
                            _hasStoredInkCanvasManipulationStateForTouchInk = false;
                        }
                    }
                    else if (inkCanvas != null && boothTool == LogicalInkTool.Select)
                    {
                        // 第一指 + 套索选择：保持 Select，让 InkCanvas 原生套索状态机完整运行。
                        // 必须关闭单指 Manipulation，否则第一指会被当作展台预览手势吞掉，
                        // InkCanvas 收不到可形成原生套索的 Stylus 输入。
                        // 第二个触点落下时再临时切 None 并打开 Manipulation，让双指手势操作预览。
                        if (inkCanvas.EditingMode != InkCanvasEditingMode.Select)
                            inkCanvas.EditingMode = InkCanvasEditingMode.Select;
                        inkCanvas.IsManipulationEnabled = false;
                    }
                    else if (inkCanvas != null
                        && (boothTool == LogicalInkTool.BoardRoam || boothTool == LogicalInkTool.Cursor)
                        && inkCanvas.EditingMode != InkCanvasEditingMode.None)
                    {
                        // 漫游/光标绝不允许滞留为 Ink，避免后续触摸被 WPF InkCanvas 收集成笔画。
                        inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    }
                    else if (inkCanvas != null
                        && (inkCanvas.EditingMode == InkCanvasEditingMode.Ink
                            || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint
                            || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke))
                    {
                        // 展台画笔/橡皮擦模式：必须保持 IsManipulationEnabled 开启，不调用 BeginTouchInkInput()。
                        // 否则第一指触摸不会被 WPF ManipulationProcessor 追踪，
                        // 导致随后第二指落下时手势识别器只能识别到单指，双指缩放和移动完全失效。
                    }
                    // 不设置 e.Handled = true，让 WPF 把触摸提升为 Manipulation 事件
                    return;
                }

                // 通用路径会把 EditingMode 临时压成 None；这里先保存原模式，供抬手时恢复
                // （否则 RestoreBoothInkEditingMode 无值可恢复，画布会永久停在 None）
                if (!_boothTouchSavedInkEditingMode.HasValue)
                    _boothTouchSavedInkEditingMode = inkCanvas.EditingMode;
                TouchDownPointsList[e.TouchDevice.Id] = InkCanvasEditingMode.None;
            }

            if (TryHandleSelectionCanvasTouchDown(e)) return;

            if (IsCurrentPageFrozen)
            {
                TryBlockFrozenPageMutation("修改冻结页面");
                e.Handled = true;
                return;
            }

            if (TryTakeOverEraserTouchFromInkCanvas(e)) return;

            if (TrackCanvasGestureTouchDown(e)) return;

            if ((inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint || inkCanvas.EditingMode == InkCanvasEditingMode.Select
                 || inkCanvas.EditingMode == InkCanvasEditingMode.EraseByStroke)
                && !isPalmEraserActive)
            {
                TryStartCanvasGesture(e);
                return;
            }

            if (drawingShapeMode != 0)
            {
                if (TryStartCanvasGesture(e)) return;
                inkCanvas.EditingMode = InkCanvasEditingMode.None;
                SetCursorBasedOnEditingMode(inkCanvas);
                inkCanvas.CaptureTouch(e.TouchDevice);
                BlackboardUIGridForInkReplay.IsHitTestVisible = false;

                isTouchDown = true;

                // 多指书写：每根手指创建独立的图形绘制会话（单步图形）。
                if (CanDrawShapesWithMultipleTouches())
                {
                    if (_shapeDrawSessions.Count == 0)
                        lastTouchDownStrokeCollection = inkCanvas.Strokes.Clone();
                    _shapeDrawSessions[e.TouchDevice.Id] = new ShapeDrawSession
                    {
                        TouchId = e.TouchDevice.Id,
                        IniP = e.GetTouchPoint(inkCanvas).Position,
                        LastTempStrokes = new StrokeCollection()
                    };
                    dec.Add(e.TouchDevice.Id);
                    return;
                }
                if (_shapeDrawSessions.Count > 0) CancelShapeDrawSessions();

                if (dec.Count == 0)
                {
                    isWaitUntilNextTouchDown = false;
                    var inkTouchPoint = e.GetTouchPoint(inkCanvas);
                    if (drawingShapeMode == 24 || drawingShapeMode == 25)
                    {
                        if (drawMultiStepShapeCurrentStep == 0)
                            iniP = inkTouchPoint.Position;
                    }
                    else
                    {
                        iniP = inkTouchPoint.Position;
                    }
                    lastTouchDownStrokeCollection = inkCanvas.Strokes.Clone();
                }
                dec.Add(e.TouchDevice.Id);
                return;
            }

            SetCursorBasedOnEditingMode(inkCanvas);
            inkCanvas.CaptureTouch(e.TouchDevice);
            BlackboardUIGridForInkReplay.IsHitTestVisible = false;
            lastTouchDownTime = DateTime.Now;
            dec.Add(e.TouchDevice.Id);

            // 插件画布手势（如 PDF 阅读器双指缩放/平移）：第二指落下 = 双指手势开始，
            // 立即取消第一指正在画的墨迹并临时切 None，避免双指手势留下残留墨迹。
            // 通用双指分支（dec.Count > 1）有 100ms 去抖窗口，那 100ms 内第一指会继续画，
            // 因此必须在此立即处理。不能设 e.Handled = true —— 会阻断 Manipulation 提升，
            // 插件手势（OnCanvasGestureStarting/Delta）收不到增量事件。
            if (_pluginCanvasGestureHandler != null && dec.Count > 1)
            {
                AbortAllActiveTouchInputs();
                if (inkCanvas != null && inkCanvas.EditingMode != InkCanvasEditingMode.None)
                {
                    lastInkCanvasEditingMode = inkCanvas.EditingMode;
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                }
                return;
            }

            if (TryHandlePalmTouch(e, true))
            {
                TryStartCanvasGesture(e);
                return;
            }
            if (TryStartCanvasGesture(e)) return;

            if (ShouldUseManualLaserStrokeCollection()
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
            {
                try
                {
                    _gpuInkHost?.SettleHeldPreviewNow();
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    var touchId = e.TouchDevice.Id;
                    var p = e.GetTouchPoint(inkCanvas).Position;
                    _activeTouchStrokeIds.Add(touchId);
                    BeginTouchInkInput();
                    CancelPauseStraightenTimer(touchId);
                    var sv = GetStrokeVisual(touchId);
                    RealtimeInkPerformanceMonitor.BeginStroke(sv, RealtimeInkInputKind.TouchInterpolated);
                    if (ShouldUseWpfLaserSpringSmoothing())
                        BeginWpfLaserSpringStroke(sv, touchId, p);
                    else
                        AppendDirectTouchPoint(sv, touchId, p, 0.5f);
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                return;
            }

            if (ShouldUseCustomWpfWetInkForTouch()
                && !MultiTouchWritingEnabled
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
            {
                try
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    var touchId = e.TouchDevice.Id;
                    var p = e.GetTouchPoint(inkCanvas).Position;
                    _activeRealtimeTouchStrokeIds.Add(touchId);
                    BeginTouchInkInput();
                    CancelPauseStraightenTimer(touchId);
                    InitializeRealtimeBrushTipStateFromPoint(touchId, p);
                    var sv = GetStrokeVisual(touchId);
                    RealtimeInkPerformanceMonitor.BeginStroke(
                        sv,
                        ShouldUseRealtimeVelocityBrushTipForTouch()
                            ? RealtimeInkInputKind.TouchVelocity
                            : RealtimeInkInputKind.TouchInterpolated);
                    if (ShouldUseCustomWpfRealtimeSmoothing())
                        StartWpfCustomRealtimeModeler(touchId, p);
                    if (!TryAppendRealtimeVelocityBrushTipInterpolatedPoints(sv, touchId, p))
                        AppendDirectTouchPoint(sv, touchId, p, 0.5f);
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                return;
            }

            if (MultiTouchWritingEnabled
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
            {
                try
                {
                    _gpuInkHost?.SettleHeldPreviewNow();
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                    var touchId = e.TouchDevice.Id;
                    var p = e.GetTouchPoint(inkCanvas).Position;
                    _activeTouchStrokeIds.Add(touchId);
                    BeginTouchInkInput();
                    CancelPauseStraightenTimer(touchId);
                    var sv = GetStrokeVisual(touchId);
                    RealtimeInkPerformanceMonitor.BeginStroke(sv, RealtimeInkInputKind.TouchInterpolated);
                    if (ShouldUseCustomWpfRealtimeSmoothing())
                        StartWpfCustomRealtimeModeler(touchId, p);
                    AppendDirectTouchPoint(sv, touchId, p, 0.5f);
                    RealtimeInkFrameScheduler.RequestRedraw(sv);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                return;
            }


            if (dec.Count == 1)
            {
                var touchPoint = e.GetTouchPoint(inkCanvas);
                centerPoint = touchPoint.Position;
                lastTouchDownStrokeCollection = inkCanvas.Strokes.Clone();
            }

            if (dec.Count > 1 || isSingleFingerDragMode || !CanUseCanvasTwoFingerGesture())
            {
                if (isInMultiTouchMode || !CanUseCanvasTwoFingerGesture()) return;
                if (inkCanvas.EditingMode == InkCanvasEditingMode.None ||
                    inkCanvas.EditingMode == InkCanvasEditingMode.Select) return;
                var timeSinceLastTouch = (DateTime.Now - lastTouchDownTime).TotalMilliseconds;
                if (timeSinceLastTouch < MULTI_TOUCH_DELAY_MS && inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
                {
                    if (!isMultiTouchTimerActive)
                    {
                        isMultiTouchTimerActive = true;
                        var remainingTime = MULTI_TOUCH_DELAY_MS - timeSinceLastTouch;
                        Task.Delay((int)remainingTime).ContinueWith(_ =>
                        {
                            Dispatcher.Invoke(() =>
                            {
                                if (!IsCanvasGestureManipulationSuppressed && dec.Count > 1
                                    && inkCanvas.EditingMode == InkCanvasEditingMode.Ink)
                                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                                isMultiTouchTimerActive = false;
                            });
                        });
                    }
                    return;
                }

                lastInkCanvasEditingMode = inkCanvas.EditingMode;
                if (inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                    && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                    && drawingShapeMode == 0)
                {
                    inkCanvas.EditingMode = InkCanvasEditingMode.None;
                }
            }
        }

        /// <summary>
        /// InkCanvas的预览触摸移动事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">触摸事件参数</param>
        /// <remarks>
        /// 空方法，预留用于处理InkCanvas的预览触摸移动事件
        /// </remarks>
        private void InkCanvas_PreviewTouchMove(object sender, TouchEventArgs e)
        {
            if (IsWpfTouchSuppressedForRawInputStack(e, false)) return;

            if (IsBoardRoamingMode)
            {
                MoveBoardRoamingContact(e.TouchDevice.Id, e.GetTouchPoint(inkCanvas).Position);
                e.Handled = true;
                return;
            }

            if (_isVideoPresenterSpecialMode && _isBoothDirectTouchGestureActive)
            {
                var boothContainer = VideoPresenterSpecialModeContainer ?? (IInputElement)inkCanvas;
                if (MoveBoothDirectTouchContact(e.TouchDevice.Id, e.GetTouchPoint(boothContainer).Position))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (TryHandleSelectionCanvasTouchMove(e)) return;
            if (TryHandleCanvasGestureTouchMove(e)) return;
            if (TryHandlePalmTouch(e, false)) return;

            var touchId = e.TouchDevice.Id;
            // 已通过漫游、选区、双指手势和手掌擦除分流，仅缓存真实书写位置，不做同步布局。
            FeedEdgeExpandHintExternalSample(e.GetTouchPoint(inkCanvas).Position);

            if (_activeRealtimeTouchStrokeIds.Contains(touchId))
            {
                if (!StrokeVisualList.TryGetValue(touchId, out var sv)) return;
                try
                {
                    if (AppendWpfTouchEventSamples(touchId, e))
                        RealtimeInkFrameScheduler.RequestRedraw(sv);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
                return;
            }

            if (_activeTouchStrokeIds.Contains(touchId))
            {
                if (!StrokeVisualList.TryGetValue(touchId, out var sv)) return;
                try
                {
                    if (AppendWpfTouchEventSamples(touchId, e))
                        RealtimeInkFrameScheduler.RequestRedraw(sv);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                }
            }
        }

        /// <summary>
        /// InkCanvas的预览触摸抬起事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">触摸事件参数</param>
        /// <remarks>
        /// 处理InkCanvas的预览触摸抬起事件，包括以下逻辑：
        /// 1. 释放所有触摸捕获
        /// 2. 启用浮动栏和黑板UI网格的命中测试
        /// 3. 如果有多个触摸设备且当前编辑模式为None，则切回之前的编辑模式
        /// 4. 从dec列表中移除当前触摸设备ID
        /// 5. 当没有触摸设备时：
        ///    - 重置单指拖动模式和等待下一次触摸按下的标志
        ///    - 如果当前不是图形绘制模式且编辑模式不是橡皮擦或选择模式，则切回之前的编辑模式
        /// 6. 如果当前处于图形绘制模式：
        ///    - 重置触摸状态
        ///    - 启用浮动栏和黑板UI网格的命中测试
        ///    - 对于双曲线等需要多步绘制的图形，根据当前步骤决定是进入下一步还是完成绘制
        ///    - 对于其他单步绘制的图形，直接完成绘制
        /// 7. 设置InkCanvas的透明度为1
        /// 8. 当没有触摸设备且笔画数量发生变化，且不是绘制长方体的第一次触摸时，保存笔画集合
        /// </remarks>
        private void InkCanvas_PreviewTouchUp(object sender, TouchEventArgs e)
        {
            if (IsWpfTouchSuppressedForRawInputStack(e, true)) return;

            // 展台：触点抬起先无条件记账（必须在 FinishPalmTouch 提前返回之前），
            // 保证 _boothDownTouchIds 与真实手指状态始终一致
            _boothDownTouchIds.Remove(e.TouchDevice.Id);

            if (IsBoardRoamingMode)
            {
                EndBoardRoamingContact(e.TouchDevice.Id);
                inkCanvas.ReleaseTouchCapture(e.TouchDevice);
                if (_boardRoamingContactIds.Count == 0)
                {
                    ViewboxFloatingBar.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                }
                e.Handled = true;
                return;
            }

            if (TryHandleSelectionCanvasTouchUp(e)) return;
            if (TryHandleCanvasGestureTouchUp(e)) return;
            if (FinishPalmTouch(e)) return;

            // 视频展台特殊模式：双指手势期间可能把 EditingMode 临时切到 None，
            // 所有手指抬起后按当前工具恢复（漫游/套索/光标不会被恢复成 Ink）。
            if (_isVideoPresenterSpecialMode)
            {
                if (_isBoothDirectTouchGestureActive
                    && _boothTouchContacts.FindIndex(c => c.Key == e.TouchDevice.Id) >= 0)
                {
                    dec.Remove(e.TouchDevice.Id);
                    inkCanvas?.ReleaseTouchCapture(e.TouchDevice);
                    EndBoothDirectTouchContact(e.TouchDevice.Id);
                    if (dec.Count == 0)
                    {
                        EndTouchInkInputIfIdle();
                        if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
                        if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                    }
                    e.Handled = true;
                    return;
                }

                EndBoothDirectTouchContact(e.TouchDevice.Id);
                // 补齐 TouchUp 与最后一次 TouchMove 之间的 WPF 历史采样，再提交笔迹。
                AppendWpfTouchEventSamples(e.TouchDevice.Id, e);
                // 多指书写：提交该触点累积的笔迹（与普通模式共用同一条提交路径）
                CommitManualTouchStroke(e.TouchDevice.Id);

                bool removedFromBoothDec = dec.Remove(e.TouchDevice.Id);
                _boothLastStrokeEndTime = DateTime.UtcNow;
                if (dec.Count == 0)
                {
                    EndTouchInkInputIfIdle();
                }

                // 单手套索走 InkCanvas 原生选择：不要提前释放触摸捕获，
                // 让 InkCanvas 在本次 TouchUp 冒泡时完成选择并自行释放捕获。
                if (dec.Count == 0 && inkCanvas?.EditingMode == InkCanvasEditingMode.Select
                    && !_boothTouchSavedInkEditingMode.HasValue)
                {
                    return;
                }

                if (drawingShapeMode != 0 && removedFromBoothDec && isTouchDown && dec.Count == 0)
                {
                    // 几何图形收尾：与普通模式一致，抬手时生成最终图形
                    isTouchDown = false;
                    if (drawingShapeMode == 24 || drawingShapeMode == 25)
                    {
                        if (drawMultiStepShapeCurrentStep == 0)
                        {
                            drawMultiStepShapeCurrentStep = 1;
                        }
                        else
                        {
                            InvokeSyntheticShapeMouseUp();
                        }
                    }
                    else
                    {
                        InvokeSyntheticShapeMouseUp();
                    }
                }
                else if (drawingShapeMode == 0 && dec.Count == 0)
                {
                    // 恢复触摸前保存的 EditingMode（失败时保证不会把画布留在 None）
                    RestoreBoothInkEditingMode("touch-up");
                }
                // 只释放当前抬起的手指捕获，绝不释放仍在屏幕上的另一指，确保再按回第二指时可继续缩放。
                inkCanvas?.ReleaseTouchCapture(e.TouchDevice);
                if (dec.Count == 0)
                {
                    if (ViewboxFloatingBar != null) ViewboxFloatingBar.IsHitTestVisible = true;
                    if (BlackboardUIGridForInkReplay != null) BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                }
                return;
            }

            var touchId = e.TouchDevice.Id;
            // TouchUp 也可能携带最后一批尚未由 TouchMove 派发的历史样本。
            AppendWpfTouchEventSamples(touchId, e);
            CommitManualTouchStroke(touchId);

            if ((inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint || inkCanvas.EditingMode == InkCanvasEditingMode.Select) && !isPalmEraserActive)
            {
                return;
            }

            // 多指几何：每根手指抬起时只收尾自己的图形，不能释放其他仍在绘制的手指的捕获。
            if (drawingShapeMode != 0 && _shapeDrawSessions.Count > 0
                && TryCompleteMultiTouchShapeSession(touchId))
            {
                inkCanvas.ReleaseTouchCapture(e.TouchDevice);
                dec.Remove(touchId);
                if (dec.Count <= 1) isMultiTouchTimerActive = false;
                if (_shapeDrawSessions.Count == 0)
                {
                    ViewboxFloatingBar.IsHitTestVisible = true;
                    BlackboardUIGridForInkReplay.IsHitTestVisible = true;
                    inkCanvas.Opacity = 1;
                }
                return;
            }

            bool removedFromDec = dec.Remove(e.TouchDevice.Id);

            // 长按几何菜单固定选中并收起后，原手指若一直未抬起直到此刻才在画布上抬起，
            // 它从未走过 InkCanvas_PreviewTouchDown（removedFromDec=false）。直接忽略，
            // 避免误触发 inkCanvas_MouseUp（导致长方体/双曲线误推进步骤或打断另一根手指的绘制）。
            if (drawingShapeMode != 0 && !removedFromDec)
            {
                if (dec.Count == 0) isWaitUntilNextTouchDown = false;
                return;
            }

            if (MultiTouchWritingEnabled || isPalmEraserActive)
                inkCanvas.ReleaseTouchCapture(e.TouchDevice);
            else
                inkCanvas.ReleaseAllTouchCaptures();
            ViewboxFloatingBar.IsHitTestVisible = true;
            BlackboardUIGridForInkReplay.IsHitTestVisible = true;

            if (dec.Count <= 1)
                isMultiTouchTimerActive = false;

            if (drawingShapeMode != 0)
            {
                bool wasActiveShapeTouch = isTouchDown && removedFromDec;
                if (dec.Count == 0) isTouchDown = false;
                ViewboxFloatingBar.IsHitTestVisible = true;
                BlackboardUIGridForInkReplay.IsHitTestVisible = true;

                if (wasActiveShapeTouch && dec.Count == 0)
                {
                    if (drawingShapeMode == 24 || drawingShapeMode == 25)
                    {
                        if (drawMultiStepShapeCurrentStep == 0)
                        {
                            drawMultiStepShapeCurrentStep = 1;
                        }
                        else
                        {
                            InvokeSyntheticShapeMouseUp();
                        }
                    }
                    else
                    {
                        InvokeSyntheticShapeMouseUp();
                    }
                }
            }

            if (dec.Count == 0)
            {
                isWaitUntilNextTouchDown = false;
            }

            if (drawingShapeMode == 0)
            {
                bool keepNoneForManualInk = ShouldKeepWpfEditingModeNoneForManualInk();
                if (dec.Count > 1)
                {
                    if (inkCanvas.EditingMode == InkCanvasEditingMode.None)
                    {
                        if (lastInkCanvasEditingMode != InkCanvasEditingMode.EraseByPoint
                            && !(keepNoneForManualInk && lastInkCanvasEditingMode == InkCanvasEditingMode.Ink))
                            inkCanvas.EditingMode = lastInkCanvasEditingMode;
                    }
                }
                else if (dec.Count == 0)
                {
                    if (!IsBoardRoamingMode)
                    {
                        isSingleFingerDragMode = false;
                        if (inkCanvas.EditingMode == InkCanvasEditingMode.None &&
                            lastInkCanvasEditingMode != InkCanvasEditingMode.None &&
                            lastInkCanvasEditingMode != InkCanvasEditingMode.EraseByPoint &&
                            !(keepNoneForManualInk && lastInkCanvasEditingMode == InkCanvasEditingMode.Ink))
                        {
                            inkCanvas.EditingMode = lastInkCanvasEditingMode;
                        }
                    }

                }
            }

            inkCanvas.Opacity = 1;

            if (dec.Count == 0)
                if (lastTouchDownStrokeCollection.Count() != inkCanvas.Strokes.Count() &&
                    !(drawingShapeMode == 9 && !isFirstTouchCuboid))
                {
                    // 笔画数量已变化（书写/擦除操作完成）
                }
        }

        /// <summary>
        /// 提交一次手动采集的触摸笔画（多指书写 / 实时笔锋）。
        /// 把 StrokeVisual 中累积的笔迹落到 inkCanvas.Strokes，并清理该触点的采集状态。
        /// 普通模式与视频展台模式共用同一条路径，保证两边行为一致。
        /// </summary>
        /// <param name="touchId">触摸设备 ID；若不在活动采集集合中则什么都不做。</param>
        private void CommitManualTouchStroke(int touchId)
        {
            bool isRealtime = _activeRealtimeTouchStrokeIds.Contains(touchId);
            // 兜底：窗口失活、外部清理等异常路径可能已经把活动集合清空，但这根触点的
            // 实时视觉仍在累积点（例如 RawInput 的触点由它自己送达抬起报文）。
            // 只要采集视觉仍存在就按正常路径提交，避免整笔在抬笔时被静默丢弃。
            if (!isRealtime && !_activeTouchStrokeIds.Contains(touchId)
                && !StrokeVisualList.ContainsKey(touchId)) return;

            StrokeVisual sv = null;
            bool committed = false;
            try
            {
                sv = GetStrokeVisual(touchId);

                // 抬笔收尾：平滑笔尖继续追最后一次原始采样（只接受单调收敛的点，过冲即停），
                // 之后统一 Flush 渲染。
                if (_rawModelers.TryGetValue(touchId, out var rawFinishModeler))
                {
                    _rawModelerOutput.Clear();
                    if (rawFinishModeler.Finish(_rawModelerOutput) > 0 && sv != null)
                    {
                        var stylusPoints = sv.Stroke?.StylusPoints;
                        float tailPressure = stylusPoints != null && stylusPoints.Count > 0
                            ? stylusPoints[stylusPoints.Count - 1].PressureFactor
                            : 0.5f;
                        _rawWidthEstimators.TryGetValue(touchId, out var tailEstimator);
                        double tailTime = _rawEstimatorLastTimes.TryGetValue(touchId, out double lastEstT)
                            ? lastEstT
                            : RawTicksToSeconds(0);
                        for (int i = 0; i < _rawModelerOutput.Count; i++)
                        {
                            tailTime += 1.0 / 360.0;
                            var pt = _rawModelerOutput[i];
                            float pf = tailEstimator != null
                                ? tailEstimator.AppendModeledPoint(pt, tailPressure, tailTime)
                                : tailPressure;
                            AppendDirectTouchPoint(sv, touchId, pt, pf);
                        }
                        _rawEstimatorLastTimes[touchId] = tailTime;
                    }
                }

                var preCommitStroke = sv?.Stroke;
                if (preCommitStroke != null)
                {
                    if (!IsFixedWidthStroke(preCommitStroke)
                        && !preCommitStroke.ContainsPropertyData(Ink.WinRT.WinRTStrokeConverter.PauseStraightenedGuid))
                    {
                        if (_rawWidthEstimators.TryGetValue(touchId, out var rawEst))
                            rawEst.ApplyTerminalTipTaper(preCommitStroke);
                        else if (_realtimeBrushTipStates.TryGetValue(touchId, out var rtTouchState))
                            rtTouchState.WidthEstimator?.ApplyTerminalTipTaper(preCommitStroke);
                    }
                }

                RealtimeInkFrameScheduler.Flush(sv);
                sv?.ClearPrediction();
                var stroke = sv?.Stroke;
                if (stroke != null)
                {
                    // 标记该笔已完成实时笔宽估算（RawInput / Inkeys），避免收笔后重复改写压感
                    if ((isRealtime || _rawWidthEstimators.ContainsKey(touchId))
                        && !stroke.ContainsPropertyData(RealtimeVelocityBrushTipAppliedGuid))
                        stroke.AddPropertyData(RealtimeVelocityBrushTipAppliedGuid, true);
                    // 诊断：确认提交时的笔宽与压感分布，定位"多指固定粗细"的来源。
                    {
                        float pMin = 1f, pMax = 0f;
                        foreach (var sp in stroke.StylusPoints)
                        {
                            if (sp.PressureFactor < pMin) pMin = sp.PressureFactor;
                            if (sp.PressureFactor > pMax) pMax = sp.PressureFactor;
                        }
                        LogHelper.WriteLogToFile(
                            $"[Raw笔] 提交 id={touchId} 点数={stroke.StylusPoints.Count} "
                            + $"宽={stroke.DrawingAttributes.Width:F2} ignoreP={stroke.DrawingAttributes.IgnorePressure} "
                            + $"p={pMin:F2}~{pMax:F2} 多指={isInMultiTouchMode}",
                            LogHelper.LogType.Trace);
                    }
                    // 实时平滑过的笔画打标记：收笔后的贝塞尔平滑不再整笔替换（所见即所写）
                    if (_rawModelers.ContainsKey(touchId)
                        && !stroke.ContainsPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid))
                        stroke.AddPropertyData(RealtimeStrokeModeler.RawRealtimeSmoothedGuid, true);
                    if (IsLaserFadeCommitStroke(stroke))
                    {
                        ProcessCommittedStroke(stroke);
                    }
                    else
                    {
                        // 先收起这一笔的自绘预览，再由主窗口画出，避免同帧双份。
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
                    RetireVisualCanvasAfterCommit(touchId);
                else
                    RemoveVisualCanvas(touchId);
                StrokeVisualList.Remove(touchId);
                SyncDirectCompositionLiveStrokes();
                VisualCanvasList.Remove(touchId);
                TouchDownPointsList.Remove(touchId);
                CleanupRealtimeBrushTipState(touchId);
                _rawModelers.Remove(touchId);
                _rawWidthEstimators.Remove(touchId);
                _rawEstimatorLastTimes.Remove(touchId);
                CancelPauseStraightenTimer(touchId);
                _activeRealtimeTouchStrokeIds.Remove(touchId);
                _activeTouchStrokeIds.Remove(touchId);
                RealtimeInkPerformanceMonitor.EndStroke(sv);
                EndTouchInkInputIfIdle();
            }
        }

        /// <summary>
        /// InkCanvas的操作开始事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">操作开始事件参数</param>
        /// <remarks>
        /// 设置操作模式为所有模式
        /// </remarks>
        private void InkCanvas_ManipulationStarting(object sender, ManipulationStartingEventArgs e)
        {
            if (IsBoardRoamingMode)
            {
                e.Mode = ManipulationModes.Translate;
                e.ManipulationContainer = InkCanvasGridForInkReplay;
                e.Handled = true;
                return;
            }

            // Booth ink is previewed with a RenderTransform on the InkCanvas root. Keep
            // manipulation coordinates in the untransformed camera container so the preview
            // transform cannot feed back into the next anchor/delta.
            if (_isVideoPresenterSpecialMode && VideoPresenterSpecialModeContainer != null)
            {
                e.ManipulationContainer = VideoPresenterSpecialModeContainer;
                e.Mode = ManipulationModes.All;
                e.Handled = true;
                return;
            }

            if (IsCanvasGestureManipulationSuppressed)
            {
                e.Handled = true;
                return;
            }

            if (_isSelectionTwoFingerGestureActive || ImageSelectionOverlay?.IsTouchMoving == true)
            {
                e.Handled = true;
                return;
            }

            // 插件画布手势（如 PDF 阅读器双指缩放/平移）：优先让插件声明手势模式。
            if (_pluginCanvasGestureHandler != null && (e.Manipulators?.Count() ?? 0) >= 2)
            {
                if (_pluginCanvasGestureHandler.OnCanvasGestureStarting(e)) return;
            }

            if (!CanUseCanvasTwoFingerGesture() || IsPendingPalmGroupGestureContest())
            {
                e.Mode = ManipulationModes.None;
                return;
            }

            e.Mode = ManipulationModes.All;
        }

        /// <summary>
        /// InkCanvas的操作惯性开始事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">操作惯性开始事件参数</param>
        /// <remarks>
        /// 空方法，预留用于处理InkCanvas的操作惯性开始事件
        /// </remarks>
        private void InkCanvas_ManipulationInertiaStarting(object sender, ManipulationInertiaStartingEventArgs e)
        {
            if (!IsBoardRoamingMode && !IsCanvasGestureManipulationSuppressed) return;
            if (Manipulation.IsManipulationActive(inkCanvas))
                Manipulation.CompleteManipulation(inkCanvas);
            e.Handled = true;
        }

        /// <summary>
        /// 主网格的操作完成事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">操作完成事件参数</param>
        /// <remarks>
        /// 处理主网格的操作完成事件，包括以下逻辑：
        /// 1. 当没有操作器时：
        ///    - 清除dec列表
        ///    - 重置单指拖动模式标志
        ///    - 如果当前不是图形绘制模式且编辑模式不是橡皮擦或选择模式，则设置编辑模式为Ink
        /// </remarks>
        private void Main_Grid_ManipulationCompleted(object sender, ManipulationCompletedEventArgs e)
        {
            if (IsBoardRoamingMode)
            {
                // 漫游由原始触点独占，旧手势结束事件不能结束当前触点的拖动。
                e.Handled = true;
                return;
            }

            // 视频展台特殊模式：手势操纵结束，清空触点记账并确保恢复用户原本的编辑模式，
            // 绝不允许由于 WPF Manipulation 截断 TouchUp 导致 EditingMode 永久锁死在 None。
            if (_isVideoPresenterSpecialMode)
            {
                CommitBoothInkPreview();
                _boothDownTouchIds.Clear();
                if (dec.Count > 0)
                {
                    dec.Clear();
                }
                RestoreBoothInkEditingMode("manipulation-completed");
                return;
            }

            if (IsCanvasGestureManipulationSuppressed)
            {
                e.Handled = true;
                return;
            }

            if (_isSelectionTwoFingerGestureActive || ImageSelectionOverlay?.IsTouchMoving == true)
            {
                e.Handled = true;
                return;
            }

            // 插件画布手势结束通知（插件内部用 _gestureActive 自保护，非手势时是无操作）。
            try { _pluginCanvasGestureHandler?.OnCanvasGestureCompleted(e); }
            catch (Exception ex) { LogHelper.WriteLogToFile($"插件画布手势结束通知失败: {ex.Message}", LogHelper.LogType.Warning); }

            if (e.Manipulators.Count() == 0)
            {
                if (dec.Count > 0)
                {
                    dec.Clear();
                }
                if (!IsBoardRoamingMode)
                {
                    isSingleFingerDragMode = false;

                    // raw 输入栈还有触点没抬起或当前为手动实时激光笔时不要抢回 Ink：
                    // 否则下一笔鼠标激光笔会被 InkCanvas 原生 DynamicRenderer 截胡而失去实时霓虹与弹簧平滑。
                    if (!HasActiveRawInput
                        && !ShouldKeepWpfEditingModeNoneForManualInk()
                        && drawingShapeMode == 0
                        && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByPoint
                        && inkCanvas.EditingMode != InkCanvasEditingMode.EraseByStroke
                        && inkCanvas.EditingMode != InkCanvasEditingMode.Select)
                    {
                        // 旧墨迹系统：触摸/手写由 WPF 内置 Ink 收集，操作结束后必须恢复
                        // EditingMode.Ink。否则下一笔落下时 EditingMode 仍为 None，
                        // InkPresenter 在落笔时刻不会启动笔画（第一笔正常、后续均无法书写）。
                        // 恢复 b9b5d38 之前的既有行为。
                        inkCanvas.EditingMode = InkCanvasEditingMode.Ink;
                        lastInkCanvasEditingMode = InkCanvasEditingMode.Ink;
                    }
                }
            }
        }

        /// <summary>
        /// 主网格的操作增量事件处理方法
        /// </summary>
        /// <param name="sender">事件发送者</param>
        /// <param name="e">操作增量事件参数</param>
        /// <remarks>
        /// 处理主网格的操作增量事件，包括以下逻辑：
        /// 1. 如果当前处于多点触控模式或禁用了双指手势，则直接返回
        /// 2. 检查是否有多个操作器
        /// 3. 检查是否应该使用双指手势
        /// 4. 如果应该使用双指手势：
        ///    - 获取位移矢量
        ///    - 创建矩阵变换
        ///    - 如果启用了双指平移，则应用平移变换
        ///    - 计算中心点（用于缩放和旋转）
        ///    - 如果启用了双指平移或旋转，则应用旋转变换
        ///    - 如果启用了双指缩放，则应用缩放变换
        ///    - 处理选中的笔画：
        ///       - 对每个选中的笔画应用变换
        ///       - 对圆形笔画更新半径和中心点
        ///       - 如果启用了双指缩放，更新笔画的宽度和高度
        ///    - 处理未选中的笔画：
        ///       - 对所有笔画应用变换
        ///       - 如果启用了双指缩放，更新笔画的宽度和高度
        ///       - 同时变换画布上的图片元素
        ///       - 对所有圆形笔画更新半径和中心点
        /// </remarks>
        private void Main_Grid_ManipulationDelta(object sender, ManipulationDeltaEventArgs e)
        {
            if (IsBoardRoamingMode)
            {
                // 不接管上一轮多指手势的增量，避免与 PreviewTouch/Stylus 平移叠加。
                e.Handled = true;
                return;
            }

            // 视频展台特殊模式：
            //   - 单指（笔模式）：在预览画面上绘制墨迹批注，走正常墨迹绘制路径，不拦截
            //   - 单指（套索/橡皮）：交给 InkCanvas 原生选择/擦除，不转发预览手势
            //   - 单指（漫游）：用于拖动预览画面
            //   - 双指（非多指书写）：用于拖动/缩放预览画面（画面与墨迹同步变换）
            // 双指时必须拦截并转发到 VideoPresenterSpecialMode_ManipulationDelta，
            // 否则笔模式（legacy WPF 湿墨 EditingMode==Ink）会落入下方通用双指路径，
            // 只缩放墨迹不缩放预览画面（画面不同步），并留下第一指的残留墨迹。
            // VideoPresenterSpecialModeContainer 在 Z 顺序最底层，触摸事件被 inkCanvas 拦截，
            // 根本到不了 Container 上的处理器，必须在此转发。
            if (_isVideoPresenterSpecialMode && inkCanvas != null)
            {
                if (_isBoothDirectTouchGestureActive)
                {
                    e.Handled = true;
                    return;
                }
                int manipulatorCount = ResolveBoothGestureFingerCount(e.Manipulators?.Count() ?? 0);
                // 图形绘制优先：绘制几何图形时不把触摸转发为预览拖动/缩放
                if (drawingShapeMode != 0) return;
                // 多指书写开启且非漫游：双指留给墨迹，不转发为预览拖动/缩放。
                // 这里只看"当前设置 + 真实触点数"，不看 _active*StrokeIds 集合
                // —— 集合是运行时状态，一旦有残留就会长期误拦/误放
                if (!IsVideoBoothRoamingActive && manipulatorCount >= 2 && MultiTouchWritingEnabled) return;
                // 单指 + 书写/擦除工具：不转发为预览拖动/缩放（与 VideoPresenterSpecialMode_ManipulationStarting 判定一致）
                if (manipulatorCount < 2 && !AllowBoothSingleFingerPreview()) return;
                VideoPresenterSpecialMode_ManipulationDelta(sender, e);
                return;
            }

            if (IsCurrentPageFrozen)
            {
                TryBlockFrozenPageMutation("移动或缩放内容");
                e.Handled = true;
                return;
            }

            // 插件画布手势（如 PDF 阅读器双指缩放/平移）：双指一律优先转发。
            // 插件返回 true 表示已接管，宿主跳过默认的墨迹/画布变换。
            if (_pluginCanvasGestureHandler != null && (e.Manipulators?.Count() ?? 0) >= 2)
            {
                if (_pluginCanvasGestureHandler.OnCanvasGestureDelta(e))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (IsCanvasGestureManipulationSuppressed)
            {
                e.Handled = true;
                return;
            }

            if (_isSelectionTwoFingerGestureActive || ImageSelectionOverlay?.IsTouchMoving == true)
            {
                e.Handled = true;
                return;
            }

            if (inkCanvas.EditingMode == InkCanvasEditingMode.EraseByPoint)
                return;

            if (MultiTouchWritingEnabled || (!CanUseCanvasTwoFingerGesture() && !IsBoardRoamingMode)) return;
            if (IsPendingPalmGroupGestureContest()) return;

            bool hasMultipleManipulators = e.Manipulators.Count() >= 2;
            bool shouldUseTwoFingerGesture = (dec.Count >= 2 && hasMultipleManipulators &&
                                             (Settings.PowerPointSettings.IsEnableTwoFingerGestureInPresentationMode ||
                                              !ArePPTControlsVisible)) ||
                                            IsBoardRoamingMode ||
                                            isSingleFingerDragMode;

            if (shouldUseTwoFingerGesture)
            {
                var md = e.DeltaManipulation;
                var trans = md.Translation; // 获得位移矢量

                var m = new Matrix();

                bool enableTranslate = IsBoardRoamingMode || GestureTwoFingerTranslateEnabledForCurrentContext;
                bool enableRotate = !IsBoardRoamingMode && GestureTwoFingerRotationEnabledForCurrentContext;
                bool enableZoom = !IsBoardRoamingMode && GestureTwoFingerZoomEnabledForCurrentContext;
                bool enableGestureTranslateOrRotate = IsBoardRoamingMode
                    || GestureTwoFingerTranslateEnabledForCurrentContext
                    || GestureTwoFingerRotationEnabledForCurrentContext;

                if (enableTranslate)
                    m.Translate(trans.X, trans.Y); // 移动

                // 计算中心点（用于缩放和旋转）
                var fe = e.Source as FrameworkElement;
                var center = new Point(fe.ActualWidth / 2, fe.ActualHeight / 2);
                center = m.Transform(center); // 转换为矩阵缩放和旋转的中心点

                if (enableGestureTranslateOrRotate)
                {
                    var rotate = md.Rotation; // 获得旋转角度

                    if (enableRotate)
                        m.RotateAt(rotate, center.X, center.Y); // 旋转
                }

                if (enableZoom)
                {
                    var scale = md.Scale; // 获得缩放倍数
                    m.ScaleAt(scale.X, scale.Y, center.X, center.Y); // 缩放
                }

                _canvasGestureDiagSource = "wpf-manipulation";
                ApplyCanvasGestureTransformation(m, md.Scale, enableZoom);
            }
        }

        private void ApplyCanvasGestureTransformation(Matrix matrix, Vector scale, bool enableZoom,
            StrokeCollection selectedStrokes = null)
        {
            var selection = selectedStrokes ?? inkCanvas.GetSelectedStrokes();
            if (selection.Count == 0
                && (_canvasGestureDeferredActive || TryBeginDeferredCanvasGesturePreview()))
            {
                UpdateDeferredCanvasGesturePreview(matrix, scale, enableZoom);
                return;
            }
            if (_canvasGestureDeferredActive)
                CommitDeferredCanvasGesturePreview();
            if (selection.Count == 0)
            {
                GpuInkZoomDiagnostics.WarningThrottled("gesture-direct-transform-fallback",
                    "gesture-direct-transform-fallback",
                    $"source={_canvasGestureDiagSource} currentMode={currentMode} " +
                    $"deferredActive={_canvasGestureDeferredActive} gpuActive={IsGpuInkActive} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(matrix)} " +
                    $"scale={GpuInkZoomDiagnostics.Vector(scale)} " +
                    $"{_gpuInkHost?.DescribeZoomPreviewState() ?? "gpuHost=null"}",
                    300);
            }

            var strokes = selection.Count > 0 ? selection : inkCanvas.Strokes;
            double angleDeg = Math.Atan2(matrix.M12, matrix.M11) * (180.0 / Math.PI);
            bool rotateTip = Math.Abs(angleDeg) > 1e-4;
            strokes.Transform(matrix, false);
            foreach (var stroke in strokes)
            {
                if (rotateTip)
                {
                    RotateStrokeTipIfNeeded(stroke, angleDeg);
                    if (_gestureTipBaselines != null && _gestureTipBaselines.TryGetValue(stroke, out var baseline))
                    {
                        baseline.Rotate(angleDeg);
                        _gestureTipBaselines[stroke] = baseline;
                    }
                }
            }
            // 缩放期间不逐帧改 Width/Height：InkPresenter 会为每条笔迹重新光栅化，
            // 手势会明显卡顿。改用笔尖变换做等价比预览，结束手势时一次性写回。
            // 少数未建立手势历史/基线的旧路径（如单指拖拽）没有基线，退回逐帧缩放。
            if (enableZoom && (Math.Abs(scale.X - 1) > 1e-9 || Math.Abs(scale.Y - 1) > 1e-9))
            {
                if (_gestureTipBaselines.Count > 0)
                {
                    PreviewGestureTipScale(scale.X, scale.Y);
                }
                else
                {
                    foreach (var stroke in strokes)
                    {
                        try
                        {
                            ScaleStrokeDrawingAttributes(stroke, scale.X, scale.Y);
                        }
                        catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    }
                }
            }
            if (selection.Count == 0) TransformCanvasImages(matrix);
            SyncCommittedInkLayerForGesture(matrix, selection.Count == 0);
            UpdateGestureCircleGeometry(strokes);
        }

        /// <summary>
        /// 按画布坐标变换图片和媒体元素，与墨迹同步平移、缩放和旋转。
        /// </summary>
        private void TransformCanvasImages(Matrix matrix)
        {
            try
            {
                for (int i = inkCanvas.Children.Count - 1; i >= 0; i--)
                {
                    var child = inkCanvas.Children[i];
                    if (child is not FrameworkElement element
                        || (child is not Image && child is not MediaElement && child is not CanvasMediaControl)) continue;
                    try
                    {
                        // 画布增量换算到元素的渲染原点，保留此前的平移、缩放和旋转。
                        var origin = VisualTreeHelper.GetOffset(element) + new Vector(
                            element.RenderTransformOrigin.X * element.ActualWidth,
                            element.RenderTransformOrigin.Y * element.ActualHeight);
                        var delta = Matrix.Identity;
                        delta.Translate(origin.X, origin.Y);
                        delta.Append(matrix);
                        delta.Translate(-origin.X, -origin.Y);

                        // 保留编辑工具使用的变换节点；克隆避免改动共享或冻结的变换。
                        var original = element.RenderTransform;
                        var group = original is TransformGroup existing ? existing.CloneCurrentValue() : new TransformGroup();
                        if (original != null && original is not TransformGroup)
                            group.Children.Add(original.CloneCurrentValue());
                        // 合并末尾增量，避免每个输入帧都增长变换列表。
                        if (group.Children.Count > 0 && group.Children[group.Children.Count - 1] is MatrixTransform tail)
                        {
                            var combined = tail.Matrix;
                            combined.Append(delta);
                            tail.Matrix = combined;
                        }
                        else
                        {
                            group.Children.Add(new MatrixTransform(delta));
                        }
                        element.SetCurrentValue(UIElement.RenderTransformProperty, group);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"变换画布元素失败 ({element.GetType().Name}): {ex.Message}", LogHelper.LogType.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"变换画布图片失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

    }
}
