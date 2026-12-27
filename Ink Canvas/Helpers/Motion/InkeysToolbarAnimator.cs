using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Helpers.Motion
{
    /// <summary>
    /// 借鉴 Inkeys（<c>UI3.Animation.cppm</c> / <c>Bar.MainContent.cpp</c> / <c>Bar.WindowGeometry.cppm</c>）
    /// 实现的浮动工具栏统一动画协调器。
    /// </summary>
    /// <remarks>
    /// 核心不变量：
    /// 1. 单一 <see cref="CompositionTarget.Rendering"/> 时钟 + 单一批次时间轴（<see cref="InkeysBatchController"/>），
    ///    杜绝多路 Storyboard/DispatcherTimer 互相覆盖或不同步；
    /// 2. 拖动把手（<see cref="HeadZIndex"/>）永远置顶且永不被施加 FLIP 位移，只允许原地按压缩放反馈；
    /// 3. 独立方形胶囊保持宽高相等，通过临时尾边距平滑动画布局占位并在落定时恢复干净非负边距，
    ///    消除 61px 台阶跳变；
    /// 4. 多组件胶囊的子项位移全部相对各自 <c>ContentPanel</c> 计算，与外层窗口/居中锚点解耦；
    /// 5. 换边（AutoFlip）采用单次 400ms 两段关键帧（收拢至 0/全透明 → 同帧中点原子换边 → 回弹张开），
    ///    全程无 Dispatcher 空隙、无 HWND 挪动。
    /// </remarks>
    internal sealed class InkeysToolbarAnimator
    {
        /// <summary>拖动把手的置顶层级：内容与退场按钮永远从它下方收拢/钻出。</summary>
        public const int HeadZIndex = 100;

        private const int ExitingItemZIndex = -1000;
        private const int ExitingSegmentZIndex = -100;
        private const double DefaultGapDip = 3.0;
        private const double DefaultSquareExtentDip = 58.0;
        private const double DefaultItemExtentDip = 46.0;
        private const double FoldHandleTuckDip = 24.0;
        private const double HiddenStartScale = ToolbarRegistry.ToolbarItemShowStartScale;
        private const double MaxFrameDeltaSeconds = 0.05;
        private const double Epsilon = 1e-4;

        private const double HeadPulseExpandSeconds = 0.10;
        private const double HeadPulseSettleSeconds = 0.16;
        private const double HeadPulseTotalSeconds = HeadPulseExpandSeconds + HeadPulseSettleSeconds;
        private const double HeadPulsePeakScale = 1.05;

        private sealed class LeafTrack
        {
            public FrameworkElement Element;
            public SegmentTrack Segment;
            public Thickness BaseMargin;
            public bool BaseMarginCaptured;
            public double NaturalExtent;
            public bool TargetVisible;
            public bool WasVisible;
            public bool IsHiding;
            public bool IsEntering;
            public double LayoutPos;
            public readonly InkeysAnimatedScalar VisualPos = new(0.0, InkeysCurve.EaseOutCubic);
            public readonly InkeysAnimatedScalar Opacity = new(1.0, InkeysCurve.EaseOutSine, clampUnit: true);
            public readonly InkeysAnimatedScalar Scale = new(1.0, InkeysCurve.EaseOutCubic);
            public ScaleTransform ScaleTransform;
            public TranslateTransform TranslateTransform;
            public TransformGroup TransformGroup;
            public bool UsingZeroFootprint;
            public readonly List<TextBlock> TextBlocks = new();
        }

        private sealed class SegmentTrack
        {
            public Border Border;
            public StackPanel ContentPanel;
            public bool IsSeparate;
            public Thickness BaseMargin;
            public double BaseLeadGap;
            public double SavedMinWidth;
            public double SavedMinHeight;
            public bool SavedMinCaptured;
            public double NaturalExtent;
            public double TargetExtent;
            public bool TargetVisible;
            public bool WasVisible;
            public bool IsHiding;
            public readonly InkeysAnimatedScalar Extent = new(0.0, InkeysCurve.EaseOutCubic);
            public readonly InkeysAnimatedScalar LeadGap = new(0.0, InkeysCurve.EaseOutCubic);
            public readonly InkeysAnimatedScalar Opacity = new(1.0, InkeysCurve.EaseOutSine, clampUnit: true);
            public readonly InkeysAnimatedScalar Scale = new(1.0, InkeysCurve.EaseOutCubic);
            public readonly List<Panel> GroupContainers = new();
            public readonly List<LeafTrack> Leaves = new();
            public ScaleTransform SeparateScaleTransform;
            public TranslateTransform SeparateTranslateTransform;
            public TransformGroup SeparateTransformGroup;
            public TranslateTransform ContentSlideTransform;
            public double LastMeasuredContentExtent;
            public bool SurfaceOpacityActive;
            public bool BackgroundWasLocal;
            public Brush SavedLocalBackground;
            public Brush AnimatedBackground;
            public double BaseBackgroundOpacity = 1.0;
            public bool BorderBrushWasLocal;
            public Brush SavedLocalBorderBrush;
            public Brush AnimatedBorderBrush;
            public double BaseBorderBrushOpacity = 1.0;
        }

        private readonly InkeysBatchController _batch = new();
        private readonly Stopwatch _clock = new();
        private long _lastTickTimestamp;
        private TimeSpan _lastRenderingTime = TimeSpan.MinValue;
        private bool _firstRenderFrameAfterStart;
        private bool _renderingHooked;

        private Panel _rootPanel;
        private bool _vertical;
        private bool _headAtEnd;
        private bool _collapsedByUser;
        private bool _hasSyncedOnce;
        private bool _animationEnabled = true;

        private FrameworkElement _headElement;
        private Thickness _headBaseMargin;
        private double _headBaseLeadGap;
        private bool _headTargetHasPredecessor;
        private readonly InkeysAnimatedScalar _headLeadGap = new(0.0, InkeysCurve.EaseOutCubic);

        private readonly List<SegmentTrack> _segments = new();
        private readonly Dictionary<Border, SegmentTrack> _segmentMap = new();
        private readonly Dictionary<FrameworkElement, LeafTrack> _leafMap = new();

        // 单次两段关键帧换边状态
        private bool _isSideSwitching;
        private bool _sideSwitchNextHeadAtEnd;
        private bool _sideSwitchMidpointFired;
        private Action _sideSwitchOnMidpoint;
        private Action _sideSwitchOnCompleted;
        private readonly InkeysAnimatedScalar _sideSwitchDriver = new(1.0, InkeysCurve.EaseInOutCubic);

        // 把手轻按缩放反馈（独立于主批次，不触发布局）
        private FrameworkElement _pulseTarget;
        private ScaleTransform _pulseTransform;
        private bool _pulseActive;
        private double _pulseElapsed;

        public event Action FrameAdvanced;
        public event Action Settled;

        public bool AnimationEnabled
        {
            get => _animationEnabled;
            set
            {
                _animationEnabled = value;
                if (!value && IsAnimating)
                {
                    SettleImmediately();
                }
            }
        }

        public double MaximumPossibleExtent { get; private set; }
        public double LastExpandedTotalExtent { get; private set; }
        public double LastExpandedContentExtent { get; private set; }

        public bool IsSideSwitching => _isSideSwitching;

        public bool IsExtentAnimating
        {
            get
            {
                if (_isSideSwitching) return true;
                if (_headLeadGap.IsActive) return true;
                for (int i = 0; i < _segments.Count; i++)
                {
                    var seg = _segments[i];
                    if (seg.Extent.IsActive || seg.LeadGap.IsActive)
                        return true;
                }
                return false;
            }
        }

        public bool IsAnimating
        {
            get
            {
                if (IsExtentAnimating || _pulseActive) return true;
                return HasActiveLeafOrSegmentScalar();
            }
        }

        /// <summary>在 <see cref="ToolbarRegistry.Populate"/> 全部组件仍为可见态时记录最大可能跨度，供小窗启动时一次性预留。</summary>
        public void RecordMaximumExtent(Panel rootPanel, bool vertical)
        {
            if (rootPanel == null) return;
            _rootPanel = rootPanel;
            _vertical = vertical;
            EnsureTrackedStructure(rootPanel, vertical);

            double measured = 0.0;
            try
            {
                rootPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                measured = vertical ? rootPanel.DesiredSize.Height : rootPanel.DesiredSize.Width;
            }
            catch
            {
                measured = 0.0;
            }

            // 模板尚未应用时（窗口未加载前）DesiredSize 可能偏小，按组件类型给保守下限兜底
            // （尤其 QuickColorPaletteControl 展开宽度约 136 DIP，远大于普通 46 DIP 按钮），
            // 确保首显窗口宽度已覆盖完全展开态，彻底避免首次切换模式时撑窗闪动。
            double fallback = DefaultSquareExtentDip;
            foreach (var seg in _segments)
            {
                if (seg.IsSeparate)
                {
                    fallback += DefaultSquareExtentDip + DefaultGapDip;
                }
                else
                {
                    double segFallback = DefaultGapDip + 16.0;
                    if (seg.Leaves.Count == 0)
                    {
                        segFallback += DefaultItemExtentDip;
                    }
                    else
                    {
                        foreach (var leaf in seg.Leaves)
                        {
                            if (leaf.Element is Controls.QuickColorPaletteControl)
                                segFallback += 140.0;
                            else
                                segFallback += DefaultItemExtentDip;
                        }
                    }
                    fallback += segFallback;
                }
            }

            // 额外留 64 DIP 安全余量覆盖主题字号/DPI 微差，保证首轮展开 100% 命中 keepWindow
            double maxExtent = Math.Max(double.IsFinite(measured) ? measured : 0.0, fallback) + 64.0;
            if (double.IsFinite(maxExtent) && maxExtent > 0.0)
            {
                MaximumPossibleExtent = maxExtent;
                if (LastExpandedTotalExtent < maxExtent)
                {
                    LastExpandedTotalExtent = maxExtent;
                }
            }
        }

        /// <summary>重建/清空工具栏前解绑旧控件并复位状态。</summary>
        public void ResetForPanel(Panel rootPanel)
        {
            if (rootPanel != null && _rootPanel != null && !ReferenceEquals(rootPanel, _rootPanel))
            {
                return;
            }

            StopRenderingLoop();
            ClearSideSwitchState(invokeCompleted: false);
            StopHeadClickPulse(restoreTransform: true);

            foreach (var seg in _segments)
            {
                RestoreSegmentToCleanState(seg, keepCurrentVisibility: true);
            }
            RestoreHeadToCleanState();
            SetRootAnimatedTextHinting(false);

            _segments.Clear();
            _segmentMap.Clear();
            _leafMap.Clear();
            _headElement = null;
            _rootPanel = null;
            _hasSyncedOnce = false;
            _collapsedByUser = false;
            _batch.Settle();
            MaximumPossibleExtent = 0.0;
            LastExpandedTotalExtent = 0.0;
            LastExpandedContentExtent = 0.0;
        }

        /// <summary>立刻将全部进行中的动画（含换边关键帧与按压缩放）落定到终态。</summary>
        public void SettleImmediately()
        {
            if (_rootPanel == null)
            {
                StopRenderingLoop();
                ClearSideSwitchState(invokeCompleted: false);
                StopHeadClickPulse(restoreTransform: true);
                _batch.Settle();
                return;
            }

            bool wasAnimating = IsAnimating;
            Action pendingCompleted = null;

            if (_isSideSwitching)
            {
                if (!_sideSwitchMidpointFired)
                {
                    _sideSwitchMidpointFired = true;
                    var onMid = _sideSwitchOnMidpoint;
                    _sideSwitchOnMidpoint = null;
                    try { onMid?.Invoke(); } catch { }
                    RefreshBaseMarginsFromRoot();
                    _headAtEnd = _sideSwitchNextHeadAtEnd;
                }

                pendingCompleted = _sideSwitchOnCompleted;
                ClearSideSwitchState(invokeCompleted: false);
            }

            StopHeadClickPulse(restoreTransform: true);
            _batch.Settle();
            SettleAllTracksToTarget();
            StopRenderingLoop();

            if (wasAnimating)
            {
                RaiseFrameAdvancedSafe();
                RaiseSettledSafe();
            }

            if (pendingCompleted != null)
            {
                try { pendingCompleted(); } catch { }
            }
        }

        /// <summary>触发拖动把手轻按弹性缩放（1.0 → 1.05 → 1.0，不触发布局）。</summary>
        public void TriggerHeadClickPulse(FrameworkElement head)
        {
            if (head == null || !_animationEnabled) return;

            if (_pulseTarget != null && !ReferenceEquals(_pulseTarget, head))
            {
                StopHeadClickPulse(restoreTransform: true);
            }

            _pulseTarget = head;
            _pulseTarget.RenderTransformOrigin = new Point(0.5, 0.5);
            if (_pulseTransform == null)
            {
                _pulseTransform = new ScaleTransform(1.0, 1.0);
            }
            else
            {
                _pulseTransform.ScaleX = 1.0;
                _pulseTransform.ScaleY = 1.0;
            }

            _pulseTarget.RenderTransform = _pulseTransform;
            _pulseElapsed = 0.0;
            _pulseActive = true;
            EnsureRenderingLoop();
        }

        /// <summary>
        /// 启动单次 400ms 连续两段关键帧换边：
        /// 前半程（EaseInCubic）收拢至 0/全透明 → 中点同帧回调 <paramref name="onMidpointFlip"/> 重排 →
        /// 后半程（EaseOutBack）从新一侧展开。
        /// </summary>
        public bool StartSideSwitch(
            Panel rootPanel,
            bool nextHeadAtEnd,
            bool mirrorContent,
            Action onMidpointFlip,
            Action onCompleted)
        {
            if (rootPanel == null) return false;

            // 先清理残留的旧换边状态
            if (_isSideSwitching)
            {
                CancelSideSwitch();
            }

            bool vertical = DetectVertical(rootPanel);
            _rootPanel = rootPanel;
            _vertical = vertical;
            EnsureTrackedStructure(rootPanel, vertical);

            // 若当前还有其他显隐补间，先落定到干净终态，使换边前后跨度精确对称。
            if (IsAnimating)
            {
                SettleAllTracksToTarget();
            }

            bool hasVisibleSegments = _segments.Any(s => s.Border.Visibility == Visibility.Visible && s.TargetVisible);

            if (!_animationEnabled || !hasVisibleSegments)
            {
                try { onMidpointFlip?.Invoke(); } catch { }
                RefreshBaseMarginsFromRoot();
                _headAtEnd = nextHeadAtEnd;
                SettleAllTracksToTarget();
                try { onCompleted?.Invoke(); } catch { }
                return true;
            }

            // 采集每个当前可见分段的自然跨度
            MeasureRootUnconstrained(rootPanel);
            foreach (var seg in _segments)
            {
                if (!seg.TargetVisible || seg.Border.Visibility != Visibility.Visible)
                {
                    seg.TargetExtent = 0.0;
                    continue;
                }

                double segExtent = MeasureSegmentNaturalExtent(seg, vertical);
                seg.NaturalExtent = segExtent;
                seg.TargetExtent = segExtent;
                seg.LastMeasuredContentExtent = MeasureContentPanelNaturalExtent(seg, vertical);
            }

            UpdateExpandedExtentCache();

            var decision = _batch.Resolve(
                fold: false,
                foldChanged: false,
                layoutChanged: true,
                layoutExpands: false,
                sideSwitch: true);

            _isSideSwitching = true;
            _sideSwitchNextHeadAtEnd = nextHeadAtEnd;
            _sideSwitchMidpointFired = false;
            _sideSwitchOnMidpoint = onMidpointFlip;
            _sideSwitchOnCompleted = onCompleted;

            _sideSwitchDriver.SetDirect(1.0);
            _sideSwitchDriver.SetTarget(
                target: 1.0,
                durationSeconds: decision.Duration,
                middle: 0.0,
                forceRestart: true,
                curveSpec: decision.ValueCurve);

            // 把手前导间距：当前在末端则从 3→0→目标，否则 0→0→目标
            double headStartGap = _headElement != null ? GetAxisLead(_headElement.Margin, vertical) : 0.0;
            double headEndGap = nextHeadAtEnd ? DefaultGapDip : 0.0;
            _headLeadGap.SetDirect(headStartGap);
            _headLeadGap.SetTarget(
                target: headEndGap,
                durationSeconds: decision.Duration,
                middle: 0.0,
                forceRestart: true,
                curveSpec: decision.ValueCurve);

            foreach (var seg in _segments)
            {
                if (!seg.TargetVisible || seg.Border.Visibility != Visibility.Visible)
                {
                    seg.Extent.SetDirect(0.0);
                    seg.LeadGap.SetDirect(0.0);
                    seg.Opacity.SetDirect(0.0);
                    seg.Scale.SetDirect(HiddenStartScale);
                    continue;
                }

                PrepareSegmentForMotion(seg, vertical);
                double curLead = GetAxisLead(seg.Border.Margin, vertical);

                seg.Extent.SetDirect(seg.TargetExtent);
                seg.Extent.SetTarget(
                    target: seg.TargetExtent,
                    durationSeconds: decision.Duration,
                    middle: 0.0,
                    forceRestart: true,
                    curveSpec: decision.ValueCurve);

                // 中点时会在 onMidpointFlip 之后用真实的新 BaseLeadGap 修正后半程目标
                seg.LeadGap.SetDirect(curLead);
                seg.LeadGap.SetTarget(
                    target: curLead,
                    durationSeconds: decision.Duration,
                    middle: 0.0,
                    forceRestart: true,
                    curveSpec: decision.ValueCurve);

                seg.Opacity.SetDirect(1.0);
                seg.Opacity.SetTarget(
                    target: 1.0,
                    durationSeconds: decision.Duration,
                    middle: 0.0,
                    forceRestart: true,
                    curveSpec: decision.OpacityCurve);

                seg.Scale.SetDirect(1.0);
                seg.Scale.SetTarget(
                    target: 1.0,
                    durationSeconds: decision.Duration,
                    middle: HiddenStartScale,
                    forceRestart: true,
                    curveSpec: decision.OpacityCurve);

                // 换边前半程所有可见组件一起滑向拖动把手并淡出（对齐 Inkeys Bar.MainContent.cpp）
                if (seg.IsSeparate)
                {
                    foreach (var leaf in seg.Leaves)
                    {
                        if (leaf.Element.Visibility != Visibility.Visible || !leaf.TargetVisible) continue;
                        leaf.Opacity.SetDirect(1.0);
                        leaf.Opacity.SetTarget(
                            target: 1.0,
                            durationSeconds: decision.Duration,
                            middle: 0.0,
                            forceRestart: true,
                            curveSpec: decision.OpacityCurve);
                    }
                }
                else
                {
                    ComputeTargetLeafLayoutPositions(seg, vertical);
                    double foldAnchorBefore = GetFoldAnchorInContent(seg);
                    foreach (var leaf in seg.Leaves)
                    {
                        if (leaf.Element.Visibility != Visibility.Visible || !leaf.TargetVisible) continue;
                        leaf.VisualPos.SetDirect(leaf.LayoutPos);
                        leaf.VisualPos.SetTarget(
                            target: leaf.LayoutPos,
                            durationSeconds: decision.Duration,
                            middle: foldAnchorBefore,
                            forceRestart: true,
                            curveSpec: decision.ValueCurve);
                        leaf.Opacity.SetDirect(1.0);
                        leaf.Opacity.SetTarget(
                            target: 1.0,
                            durationSeconds: decision.Duration,
                            middle: 0.0,
                            forceRestart: true,
                            curveSpec: decision.OpacityCurve);
                        leaf.Scale.SetDirect(1.0);
                        leaf.Scale.SetTarget(
                            target: 1.0,
                            durationSeconds: decision.Duration,
                            middle: HiddenStartScale,
                            forceRestart: true,
                            curveSpec: decision.OpacityCurve);
                    }
                }
            }

            if (_headElement != null)
            {
                Panel.SetZIndex(_headElement, HeadZIndex);
            }

            SetRootAnimatedTextHinting(true);
            ApplyFrameToVisuals();
            EnsureRenderingLoop();
            RaiseFrameAdvancedSafe();
            return true;
        }

        /// <summary>取消进行中的换边关键帧并把控件恢复到干净状态（不触发完成回调）。</summary>
        public void CancelSideSwitch()
        {
            if (!_isSideSwitching) return;

            ClearSideSwitchState(invokeCompleted: false);
            _batch.Settle();
            SettleAllTracksToTarget();
            if (!_pulseActive) StopRenderingLoop();
            RaiseFrameAdvancedSafe();
            RaiseSettledSafe();
        }

        /// <summary>同步各分段与组件的显隐状态，驱动统一批次过渡动画。</summary>
        public void SyncVisibility(
            Panel rootPanel,
            Dictionary<string, bool> context,
            bool collapsedByUser,
            bool mirrorIcons,
            bool animate,
            string activeToolMode = null,
            int activePenType = 0)
        {
            if (rootPanel == null) return;

            bool vertical = DetectVertical(rootPanel);
            bool rootChanged = !ReferenceEquals(_rootPanel, rootPanel) || _vertical != vertical;
            _rootPanel = rootPanel;
            _vertical = vertical;
            EnsureTrackedStructure(rootPanel, vertical);

            bool currentHeadAtEnd = DetectHeadAtEnd(rootPanel);
            if (_headAtEnd != currentHeadAtEnd)
            {
                EnsureTrackedStructure(rootPanel, vertical, forceRefresh: true);
            }
            bool effectiveAnimate = animate && _animationEnabled && _hasSyncedOnce && !rootChanged;

            // 先纯函数评估每个叶子与分段的目标显隐（不改写任何 UI 属性，便于做严格幂等检查）
            var nextLeafVisible = new Dictionary<LeafTrack, bool>(_leafMap.Count);
            var nextSegVisible = new Dictionary<SegmentTrack, bool>(_segments.Count);

            foreach (var seg in _segments)
            {
                var borderRuleset = ToolbarRegistry.GetHidingRuleset(seg.Border);
                bool borderHidden = borderRuleset != null && ToolbarRegistry.EvaluateRuleset(borderRuleset, context);
                bool anyLeafVisible = false;

                EvaluateContainerTargets(
                    seg.ContentPanel,
                    context,
                    borderHidden,
                    activeToolMode,
                    activePenType,
                    nextLeafVisible,
                    ref anyLeafVisible);
                nextSegVisible[seg] = anyLeafVisible;
            }

            // 严格幂等检查：若所有目标显隐、收起态、朝向均未变化，直接无操作返回，
            // 防止上游重复调用 UpdateToolbarComponentVisibility 打断正在播放的动画。
            bool targetsChanged = !_hasSyncedOnce || rootChanged || _collapsedByUser != collapsedByUser || _headAtEnd != currentHeadAtEnd;
            if (!targetsChanged)
            {
                foreach (var kv in nextLeafVisible)
                {
                    if (kv.Key.TargetVisible != kv.Value)
                    {
                        targetsChanged = true;
                        break;
                    }
                }
            }
            if (!targetsChanged)
            {
                foreach (var kv in nextSegVisible)
                {
                    if (kv.Key.TargetVisible != kv.Value)
                    {
                        targetsChanged = true;
                        break;
                    }
                }
            }

            if (!targetsChanged)
            {
                if (!effectiveAnimate && IsAnimating)
                {
                    SettleImmediately();
                }
                return;
            }

            // 若此时正在换边且出现了新的显隐变化，先无缝中止换边状态（保留各标量当前值以连续衔接）
            if (_isSideSwitching)
            {
                ClearSideSwitchState(invokeCompleted: false);
            }

            bool foldChanged = _hasSyncedOnce && _collapsedByUser != collapsedByUser;
            _collapsedByUser = collapsedByUser;
            _headAtEnd = currentHeadAtEnd;
            _hasSyncedOnce = true;

            if (_headElement != null)
            {
                Panel.SetZIndex(_headElement, HeadZIndex);
            }

            // 非动画模式（首轮同步或关闭工具栏动画）：瞬时干净落定
            if (!effectiveAnimate)
            {
                foreach (var seg in _segments)
                {
                    seg.TargetVisible = nextSegVisible[seg];
                    seg.WasVisible = seg.TargetVisible;
                    seg.IsHiding = false;
                    foreach (var leaf in seg.Leaves)
                    {
                        leaf.TargetVisible = nextLeafVisible.TryGetValue(leaf, out bool lv) && lv;
                        leaf.WasVisible = leaf.TargetVisible;
                        leaf.IsHiding = false;
                        leaf.IsEntering = false;
                    }
                }

                RefreshBaseMarginsFromRoot();
                _batch.Settle();
                SettleAllTracksToTarget();
                UpdateExpandedExtentCache();
                if (!_pulseActive) StopRenderingLoop();
                return;
            }

            // ── 动画同步路径：单批次时钟 + 局部坐标系连续重定向 ──

            // 1. 捕获当前视觉起点（必须在修改任何 Visibility 之前完成）
            double totalBeforeExtent = ComputeCurrentVisualTotalExtent(vertical);
            var capturedLeafPos = new Dictionary<LeafTrack, double>(_leafMap.Count);
            var capturedSegExtent = new Dictionary<SegmentTrack, double>(_segments.Count);
            var capturedSegLead = new Dictionary<SegmentTrack, double>(_segments.Count);
            var capturedSegOpacity = new Dictionary<SegmentTrack, double>(_segments.Count);
            var capturedSegScale = new Dictionary<SegmentTrack, double>(_segments.Count);
            var capturedSegWasVis = new Dictionary<SegmentTrack, bool>(_segments.Count);
            double capturedHeadLead = _headElement != null ? GetAxisLead(_headElement.Margin, vertical) : 0.0;

            foreach (var seg in _segments)
            {
                bool segVisNow = seg.Border.Visibility == Visibility.Visible;
                capturedSegWasVis[seg] = segVisNow && !seg.IsHiding;
                capturedSegLead[seg] = seg.LeadGap.IsActive ? seg.LeadGap.Val : (segVisNow ? GetAxisLead(seg.Border.Margin, vertical) : 0.0);
                capturedSegOpacity[seg] = seg.Opacity.IsActive ? seg.Opacity.Val : (segVisNow && !seg.IsHiding ? 1.0 : 0.0);
                capturedSegScale[seg] = seg.Scale.IsActive ? seg.Scale.Val : (segVisNow ? 1.0 : HiddenStartScale);

                if (seg.Extent.IsActive)
                {
                    capturedSegExtent[seg] = seg.Extent.Val;
                }
                else if (segVisNow)
                {
                    double cur = MeasureSegmentCurrentExtent(seg, vertical);
                    capturedSegExtent[seg] = cur;
                    if (cur > 0.5) seg.NaturalExtent = cur;
                }
                else
                {
                    capturedSegExtent[seg] = 0.0;
                }

                // 捕获该段内所有可见（非退场）叶子的当前视觉位置（相对 ContentPanel）
                CaptureLeafPositionsInContentPanel(seg, vertical, capturedLeafPos);
            }

            // 2. 更新每项的目标状态，并计算各分段的终态自然跨度与新布局槽位
            double totalTargetExtent = _headElement != null ? MeasureHeadExtent(vertical) : 0.0;
            bool anyContentVisibleAfter = false;

            // 先把前导间距目标按“终态哪些根子项可见”精确算出来
            bool seenVisibleRootChild = false;
            var segTargetLeadMap = new Dictionary<SegmentTrack, double>(_segments.Count);
            double headTargetLead = 0.0;
            foreach (var child in rootPanel.Children.OfType<FrameworkElement>())
            {
                if (ReferenceEquals(child, _headElement))
                {
                    headTargetLead = seenVisibleRootChild ? DefaultGapDip : 0.0;
                    _headTargetHasPredecessor = seenVisibleRootChild;
                    seenVisibleRootChild = true;
                }
                else if (child is Border b && _segmentMap.TryGetValue(b, out var seg))
                {
                    bool vis = nextSegVisible[seg];
                    segTargetLeadMap[seg] = (vis && seenVisibleRootChild) ? DefaultGapDip : 0.0;
                    if (vis)
                    {
                        seenVisibleRootChild = true;
                        anyContentVisibleAfter = true;
                    }
                }
            }
            totalTargetExtent += headTargetLead;

            // 逐段计算终态目标跨度与每项在 ContentPanel 内的终态槽位
            foreach (var seg in _segments)
            {
                bool segTargetVis = nextSegVisible[seg];
                seg.WasVisible = capturedSegWasVis[seg];
                seg.TargetVisible = segTargetVis;

                // 先把所有组面板展开以便测量目标布局，同时按目标显隐设置叶子状态
                foreach (var group in seg.GroupContainers)
                {
                    group.Visibility = Visibility.Visible;
                }

                foreach (var leaf in seg.Leaves)
                {
                    bool leafTargetVis = nextLeafVisible.TryGetValue(leaf, out bool lv) && lv;
                    bool leafWasVis = leaf.Element.Visibility == Visibility.Visible && !leaf.IsHiding;
                    leaf.WasVisible = leafWasVis;
                    leaf.TargetVisible = leafTargetVis;

                    if (leafTargetVis)
                    {
                        // 正在入场或保持可见：恢复正常边距占槽位
                        RestoreLeafMarginForLayout(leaf);
                        leaf.Element.Visibility = Visibility.Visible;
                        leaf.Element.IsHitTestVisible = true;
                        Panel.SetZIndex(leaf.Element, 0);
                        leaf.IsHiding = false;
                        leaf.IsEntering = !leafWasVis;
                    }
                    else
                    {
                        // 暂时折叠以精确测量纯终态跨度，稍后需要退场动画的叶子会以零占位边距保持可见
                        RestoreLeafMarginForLayout(leaf);
                        leaf.Element.Visibility = Visibility.Collapsed;
                        leaf.IsEntering = false;
                    }
                }

                // 测量纯终态的段跨度与每个可见叶子的目标槽位
                if (segTargetVis)
                {
                    seg.Border.Visibility = Visibility.Visible;
                    seg.Border.ClearValue(vertical ? FrameworkElement.HeightProperty : FrameworkElement.WidthProperty);
                    RestoreSegmentMinSize(seg);
                    seg.Border.Margin = seg.BaseMargin;

                    seg.ContentPanel.InvalidateMeasure();
                    seg.Border.InvalidateMeasure();
                    seg.Border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

                    double naturalSegExtent = MeasureSegmentNaturalExtent(seg, vertical);
                    seg.NaturalExtent = naturalSegExtent;
                    seg.TargetExtent = naturalSegExtent;
                    seg.LastMeasuredContentExtent = MeasureContentPanelNaturalExtent(seg, vertical);

                    // 计算每个可见叶子在 ContentPanel 内的精确目标槽位
                    ComputeTargetLeafLayoutPositions(seg, vertical);

                    totalTargetExtent += seg.TargetExtent + segTargetLeadMap[seg];
                }
                else
                {
                    seg.TargetExtent = 0.0;
                }
            }

            // 3. 用 Inkeys 批次控制器统一决定曲线与剩余时长
            bool layoutExpands = totalTargetExtent > totalBeforeExtent + 0.5;
            var decision = _batch.Resolve(
                fold: collapsedByUser,
                foldChanged: foldChanged,
                layoutChanged: true,
                layoutExpands: layoutExpands,
                sideSwitch: false);

            // 4. 配置把手前导间距动画（解决 headAtEnd 全部收起时残留 3px 缝隙的问题）
            _headLeadGap.SetDirect(capturedHeadLead);
            _headLeadGap.SetTarget(
                target: headTargetLead,
                durationSeconds: decision.Duration,
                forceRestart: decision.ForceRestart,
                curveSpec: decision.ValueCurve);

            // 5. 配置每个分段及其内部叶子的动画标量
            foreach (var seg in _segments)
            {
                bool segTargetVis = seg.TargetVisible;
                double startExtent = capturedSegExtent[seg];
                double startLead = capturedSegLead[seg];
                double startOpacity = capturedSegOpacity[seg];
                double startScale = capturedSegScale[seg];
                double targetLead = segTargetLeadMap.TryGetValue(seg, out double tl) ? tl : 0.0;

                if (!segTargetVis && !seg.WasVisible && !seg.Extent.IsActive && !seg.IsHiding)
                {
                    // 本来就不可见且继续不可见：直接保持 Collapsed
                    seg.Border.Visibility = Visibility.Collapsed;
                    seg.IsHiding = false;
                    seg.Extent.SetDirect(0.0);
                    seg.LeadGap.SetDirect(0.0);
                    seg.Opacity.SetDirect(0.0);
                    seg.Scale.SetDirect(HiddenStartScale);
                    CollapseEmptyGroups(seg);
                    continue;
                }

                // 整段正在收起
                seg.IsHiding = !segTargetVis;
                PrepareSegmentForMotion(seg, vertical);
                seg.Border.Visibility = Visibility.Visible;

                if (seg.IsSeparate)
                {
                    // 独立方形分段：保持自身固定方寸，通过 Extent(占位) + Opacity + Scale 平滑进出
                    if (seg.NaturalExtent < 1.0)
                    {
                        seg.Border.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        seg.NaturalExtent = Math.Max(DefaultSquareExtentDip, MeasureSegmentNaturalExtent(seg, vertical));
                    }

                    double endExtent = segTargetVis ? seg.NaturalExtent : 0.0;
                    seg.TargetExtent = endExtent;

                    seg.Extent.SetDirect(startExtent);
                    seg.Extent.SetTarget(endExtent, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                    seg.LeadGap.SetDirect(startLead);
                    seg.LeadGap.SetTarget(targetLead, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                    seg.Opacity.SetDirect(startOpacity);
                    seg.Opacity.SetTarget(segTargetVis ? 1.0 : 0.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);

                    seg.Scale.SetDirect(startScale);
                    seg.Scale.SetTarget(segTargetVis ? 1.0 : HiddenStartScale, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                    // 独立方形内部叶子不单独滑位，整体随方形胶囊同步透明度
                    foreach (var leaf in seg.Leaves)
                    {
                        if (segTargetVis && leaf.TargetVisible)
                        {
                            leaf.Element.Visibility = Visibility.Visible;
                            leaf.Element.IsHitTestVisible = true;
                            leaf.IsHiding = false;
                            leaf.Opacity.SetDirect(startOpacity);
                            leaf.Opacity.SetTarget(1.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);
                        }
                        else if (!segTargetVis && leaf.WasVisible)
                        {
                            // 整段淡出时保留内部图标可见并随段淡出（符合 ComponentCases 断言）
                            leaf.Element.Visibility = Visibility.Visible;
                            leaf.Element.IsHitTestVisible = false;
                            leaf.IsHiding = true;
                            leaf.Opacity.SetDirect(startOpacity);
                            leaf.Opacity.SetTarget(0.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);
                        }
                        else
                        {
                            leaf.Element.Visibility = Visibility.Collapsed;
                            leaf.IsHiding = false;
                            leaf.Opacity.SetDirect(0.0);
                        }
                        leaf.VisualPos.SetDirect(0.0);
                        leaf.Scale.SetDirect(1.0);
                    }
                }
                else
                {
                    // 多组件胶囊分段
                    double endExtent = segTargetVis ? seg.TargetExtent : 0.0;
                    seg.Extent.SetDirect(startExtent);
                    seg.Extent.SetTarget(endExtent, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                    seg.LeadGap.SetDirect(startLead);
                    seg.LeadGap.SetTarget(targetLead, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                    seg.Opacity.SetDirect(startOpacity);
                    seg.Opacity.SetTarget(segTargetVis ? 1.0 : 0.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);

                    seg.Scale.SetDirect(1.0);

                    ConfigureCapsuleLeavesMotion(seg, vertical, segTargetVis, foldChanged, capturedLeafPos, decision);
                }
            }

            if (anyContentVisibleAfter && !collapsedByUser)
            {
                UpdateExpandedExtentCache(totalTargetExtent);
            }

            SetRootAnimatedTextHinting(true);
            ApplyFrameToVisuals();

            if (IsAnimating)
            {
                EnsureRenderingLoop();
                RaiseFrameAdvancedSafe();
            }
            else
            {
                SettleAllTracksToTarget();
                RaiseFrameAdvancedSafe();
                RaiseSettledSafe();
            }
        }

        public bool TryGetAnimatedEnvelope(out double relativeMin, out double relativeMax)
        {
            relativeMin = 0.0;
            relativeMax = 0.0;
            if (!IsExtentAnimating) return false;

            double currentSum = _headLeadGap.Val;
            double minSum = _headLeadGap.PredictRange().Minimum;
            double maxSum = _headLeadGap.PredictRange().Maximum;

            for (int i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                if (seg.Border.Visibility != Visibility.Visible && !seg.Extent.IsActive) continue;

                currentSum += Math.Max(0.0, seg.Extent.Val) + Math.Max(0.0, seg.LeadGap.Val);
                var (eMin, eMax) = seg.Extent.PredictRange();
                var (gMin, gMax) = seg.LeadGap.PredictRange();
                minSum += Math.Max(0.0, eMin) + Math.Max(0.0, gMin);
                maxSum += Math.Max(0.0, eMax) + Math.Max(0.0, gMax);
            }

            relativeMin = minSum - currentSum;
            relativeMax = maxSum - currentSum;
            return true;
        }

        public double PredictMaxHalfExtent(bool vertical)
        {
            double maxExtent = Math.Max(MaximumPossibleExtent, LastExpandedTotalExtent);
            return maxExtent > 0.0 ? maxExtent : DefaultSquareExtentDip;
        }

        public double PredictedExpansionExtentDelta(bool vertical)
        {
            if (!IsExtentAnimating) return 0.0;

            double currentSum = _headLeadGap.Val;
            double peakSum = _headLeadGap.PredictRange().Maximum;

            for (int i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                if (seg.Border.Visibility != Visibility.Visible && !seg.Extent.IsActive) continue;

                currentSum += Math.Max(0.0, seg.Extent.Val) + Math.Max(0.0, seg.LeadGap.Val);
                peakSum += Math.Max(0.0, seg.Extent.PredictRange().Maximum)
                         + Math.Max(0.0, seg.LeadGap.PredictRange().Maximum);
            }

            return Math.Max(0.0, peakSum - currentSum);
        }

        public bool IsElementHiding(FrameworkElement element)
        {
            if (element == null) return false;
            if (_isSideSwitching) return true;

            if (_leafMap.TryGetValue(element, out var leaf))
            {
                return leaf.IsHiding || !leaf.TargetVisible || leaf.Segment.IsHiding;
            }

            if (element is Border border && _segmentMap.TryGetValue(border, out var seg))
            {
                return seg.IsHiding || !seg.TargetVisible;
            }

            return false;
        }

        public bool IsElementMoving(FrameworkElement element)
        {
            if (element == null) return false;
            if (_isSideSwitching) return true;

            if (_leafMap.TryGetValue(element, out var leaf))
            {
                if (leaf.VisualPos.IsActive || leaf.IsHiding || leaf.IsEntering) return true;
                if (leaf.Segment.Extent.IsActive || leaf.Segment.LeadGap.IsActive) return true;

                // 若同层前置分段正在伸缩，本元素相对根面板的位置同样在变化
                for (int i = 0; i < _segments.Count; i++)
                {
                    var s = _segments[i];
                    if (ReferenceEquals(s, leaf.Segment)) break;
                    if (s.Extent.IsActive || s.LeadGap.IsActive) return true;
                }
            }

            return false;
        }

        // ─────────────────────────── 帧驱动主循环 ───────────────────────────

        private void EnsureRenderingLoop()
        {
            if (_renderingHooked) return;
            _renderingHooked = true;
            if (!_clock.IsRunning) _clock.Start();
            _lastTickTimestamp = _clock.ElapsedTicks;
            _lastRenderingTime = TimeSpan.MinValue;
            _firstRenderFrameAfterStart = true;
            CompositionTarget.Rendering += OnRendering;
        }

        private void StopRenderingLoop()
        {
            if (!_renderingHooked) return;
            _renderingHooked = false;
            _lastRenderingTime = TimeSpan.MinValue;
            _firstRenderFrameAfterStart = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object sender, EventArgs e)
        {
            if (e is RenderingEventArgs rea)
            {
                if (rea.RenderingTime == _lastRenderingTime) return;
                _lastRenderingTime = rea.RenderingTime;
            }

            long now = _clock.ElapsedTicks;
            double dt = _lastTickTimestamp > 0
                ? (double)(now - _lastTickTimestamp) / Stopwatch.Frequency
                : 0.0;
            _lastTickTimestamp = now;

            if (!double.IsFinite(dt) || dt < 0.0) dt = 0.0;
            if (_firstRenderFrameAfterStart)
            {
                _firstRenderFrameAfterStart = false;
                if (dt > 1.0 / 60.0) dt = 1.0 / 60.0;
            }
            if (dt > MaxFrameDeltaSeconds) dt = MaxFrameDeltaSeconds;

            double speedRate = AnimationSpeed.Multiplier;
            if (!double.IsFinite(speedRate) || speedRate <= 0.0) speedRate = 1.0;

            bool anyChanged = false;
            bool midpointHit = false;

            if (_pulseActive)
            {
                anyChanged |= AdvanceHeadClickPulse(dt, speedRate);
            }

            bool batchWasActive = IsExtentAnimating || HasActiveLeafOrSegmentScalar();
            if (batchWasActive)
            {
                _batch.Timeline.Advance(dt, speedRate);

                if (_isSideSwitching)
                {
                    var driverRes = _sideSwitchDriver.Advance(dt, speedRate, _animationEnabled);
                    anyChanged |= driverRes.Changed;
                    midpointHit = driverRes.ReachedMidpoint && !_sideSwitchMidpointFired;
                }

                anyChanged |= _headLeadGap.Advance(dt, speedRate, _animationEnabled).Changed;

                for (int i = 0; i < _segments.Count; i++)
                {
                    var seg = _segments[i];
                    anyChanged |= seg.Extent.Advance(dt, speedRate, _animationEnabled).Changed;
                    anyChanged |= seg.LeadGap.Advance(dt, speedRate, _animationEnabled).Changed;
                    anyChanged |= seg.Opacity.Advance(dt, speedRate, _animationEnabled).Changed;
                    anyChanged |= seg.Scale.Advance(dt, speedRate, _animationEnabled).Changed;

                    for (int j = 0; j < seg.Leaves.Count; j++)
                    {
                        var leaf = seg.Leaves[j];
                        anyChanged |= leaf.VisualPos.Advance(dt, speedRate, _animationEnabled).Changed;
                        anyChanged |= leaf.Opacity.Advance(dt, speedRate, _animationEnabled).Changed;
                        anyChanged |= leaf.Scale.Advance(dt, speedRate, _animationEnabled).Changed;
                    }
                }

                // 单帧关键帧中点原子换边：此刻全部内容 Extent=0、Opacity=0，只剩 58x58 拖动把手可见
                if (midpointHit)
                {
                    _sideSwitchMidpointFired = true;
                    ApplyFrameToVisuals();

                    var onMid = _sideSwitchOnMidpoint;
                    _sideSwitchOnMidpoint = null;
                    try { onMid?.Invoke(); } catch { }

                    _headAtEnd = _sideSwitchNextHeadAtEnd;
                    RefreshBaseMarginsFromRoot();

                    // 按换边后新的根子项顺序，修正后半程每个分段与把手的目标前导间距
                    UpdateSideSwitchSecondHalfLeadTargets();
                    anyChanged = true;
                }

                bool stillRunningBatch = HasActiveLeafOrSegmentScalar() || (_isSideSwitching && _sideSwitchDriver.IsActive);
                if (!stillRunningBatch)
                {
                    Action completed = null;
                    if (_isSideSwitching)
                    {
                        completed = _sideSwitchOnCompleted;
                        ClearSideSwitchState(invokeCompleted: false);
                    }

                    _batch.Settle();
                    SettleAllTracksToTarget();
                    UpdateExpandedExtentCache();

                    if (!_pulseActive) StopRenderingLoop();

                    RaiseSettledSafe();

                    if (completed != null)
                    {
                        try { completed(); } catch { }
                    }
                    return;
                }

                if (anyChanged)
                {
                    ApplyFrameToVisuals();
                    RaiseFrameAdvancedSafe();
                }
            }
            else if (!_pulseActive)
            {
                StopRenderingLoop();
            }
        }

        private bool HasActiveLeafOrSegmentScalar()
        {
            if (_headLeadGap.IsActive) return true;
            for (int i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                if (seg.Extent.IsActive || seg.LeadGap.IsActive || seg.Opacity.IsActive || seg.Scale.IsActive)
                    return true;
                for (int j = 0; j < seg.Leaves.Count; j++)
                {
                    var leaf = seg.Leaves[j];
                    if (leaf.VisualPos.IsActive || leaf.Opacity.IsActive || leaf.Scale.IsActive)
                        return true;
                }
            }
            return false;
        }

        private bool AdvanceHeadClickPulse(double dt, double speedRate)
        {
            if (!_pulseActive || _pulseTarget == null) return false;

            _pulseElapsed += dt * speedRate;
            if (_pulseElapsed >= HeadPulseTotalSeconds || !_animationEnabled)
            {
                StopHeadClickPulse(restoreTransform: true);
                return true;
            }

            double scale;
            if (_pulseElapsed <= HeadPulseExpandSeconds)
            {
                double t = InkeysCurveMath.Clamp01(_pulseElapsed / HeadPulseExpandSeconds);
                scale = 1.0 + (HeadPulsePeakScale - 1.0) * InkeysCurveMath.Apply(InkeysCurve.EaseOutCubic, t);
            }
            else
            {
                double t = InkeysCurveMath.Clamp01((_pulseElapsed - HeadPulseExpandSeconds) / HeadPulseSettleSeconds);
                scale = HeadPulsePeakScale + (1.0 - HeadPulsePeakScale) * InkeysCurveMath.Apply(InkeysCurve.EaseInOutCubic, t);
            }

            if (_pulseTransform != null)
            {
                _pulseTransform.ScaleX = scale;
                _pulseTransform.ScaleY = scale;
            }
            return true;
        }

        private void StopHeadClickPulse(bool restoreTransform)
        {
            if (restoreTransform && _pulseTarget != null)
            {
                if (ReferenceEquals(_pulseTarget.RenderTransform, _pulseTransform))
                {
                    _pulseTarget.RenderTransform = Transform.Identity;
                }
            }
            _pulseActive = false;
            _pulseElapsed = 0.0;
            _pulseTarget = null;
        }

        // ─────────────────────────── 视觉写入与落定 ───────────────────────────

        private void ApplyFrameToVisuals()
        {
            bool vertical = _vertical;

            if (_headElement != null)
            {
                double headLead = Math.Max(0.0, _headLeadGap.Val);
                _headElement.Margin = BuildLeadOnlyMargin(_headBaseMargin, headLead, vertical);
                Panel.SetZIndex(_headElement, HeadZIndex);
            }

            for (int i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                if (seg.Border.Visibility != Visibility.Visible) continue;

                double extentVal = Math.Max(0.0, seg.Extent.Val);
                double leadVal = Math.Max(0.0, seg.LeadGap.Val);
                double opacityVal = InkeysCurveMath.Clamp01(seg.Opacity.Val);

                if (seg.IsSeparate)
                {
                    // 独立方形分段：绝不压扁 Width/Height，保持正方形外观；
                    // 通过尾边距实现连续 0..58 布局占位，杜绝 61px 台阶跳变。
                    double natural = Math.Max(1.0, seg.NaturalExtent);
                    double trail = extentVal - natural;
                    seg.Border.Margin = BuildLeadTrailMargin(seg.BaseMargin, leadVal, trail, vertical);

                    // 严格对齐 Inkeys 单幂透明度曲线（EaseInSine / EaseOutSine / EaseOutCubic）：
                    // WPF 父 Border.Opacity 会与子元素及画刷相乘，拆成 √p × √p = p，
                    // 使背景、边框、内部图标三个渲染通道都精确呈现单幂 Inkeys 淡化曲线而非 p²。
                    if (opacityVal < 0.9999)
                    {
                        double rootOpacity = Math.Sqrt(opacityVal);
                        seg.Border.Opacity = rootOpacity;
                        ApplySegmentSurfaceOpacity(seg, rootOpacity);

                        for (int j = 0; j < seg.Leaves.Count; j++)
                        {
                            var leaf = seg.Leaves[j];
                            if (leaf.Element.Visibility == Visibility.Visible)
                            {
                                double lp = InkeysCurveMath.Clamp01(leaf.Opacity.Val);
                                leaf.Element.Opacity = Math.Sqrt(lp);
                            }
                        }
                    }
                    else
                    {
                        RestoreSegmentSurfaceOpacity(seg);
                        seg.Border.Opacity = 1.0;

                        for (int j = 0; j < seg.Leaves.Count; j++)
                        {
                            var leaf = seg.Leaves[j];
                            if (leaf.Element.Visibility == Visibility.Visible)
                            {
                                leaf.Element.Opacity = InkeysCurveMath.Clamp01(leaf.Opacity.Val);
                            }
                        }
                    }

                    double scaleVal = Math.Max(0.05, seg.Scale.Val);
                    // 位于把手后侧（右/下）的方形胶囊收起时向左/上滑入相邻胶囊或拖动把手后方；
                    // 位于把手前侧（左/上）时由整栏右/下移补偿自然带入相邻胶囊或拖动把手后方。
                    double tuck = IsSegmentBeforeHead(seg) ? 0.0 : (extentVal - natural);
                    ApplySeparateSegmentTransform(seg, scaleVal, tuck, vertical);

                    Panel.SetZIndex(seg.Border, seg.IsHiding || opacityVal < 0.99 ? ExitingSegmentZIndex : 0);
                }
                else
                {
                    // 多组件胶囊分段
                    if (vertical)
                    {
                        seg.Border.Height = extentVal;
                    }
                    else
                    {
                        seg.Border.Width = extentVal;
                    }

                    seg.Border.Margin = BuildLeadOnlyMargin(seg.BaseMargin, leadVal, vertical);

                    // 严格对齐 Inkeys（Bar.MainContent.cpp）：主栏背景/边框与内部按钮各自独立走单幂 pctCurve，
                    // 不把 opacityVal 写到 Border.Opacity 上（否则 WPF 视觉树叠加会把按钮淡化扭曲成 pct²）。
                    seg.Border.Opacity = 1.0;
                    if (opacityVal < 0.9999)
                    {
                        ApplySegmentSurfaceOpacity(seg, opacityVal);
                    }
                    else
                    {
                        RestoreSegmentSurfaceOpacity(seg);
                    }

                    seg.Border.ClipToBounds = true;
                    Panel.SetZIndex(seg.Border, seg.IsHiding ? ExitingSegmentZIndex : 0);

                    // 内容面板保持恒等变换：叶子自身的 VisualPos 动画已按“相对把手的准确几何取消律”
                    // 同时覆盖左/右/上/下及任意自定义排序下的收拢入把手与从把手展开轨迹。
                    ApplyContentPanelSlide(seg, 0.0, vertical);

                    for (int j = 0; j < seg.Leaves.Count; j++)
                    {
                        var leaf = seg.Leaves[j];
                        if (leaf.Element.Visibility != Visibility.Visible) continue;

                        double delta = leaf.VisualPos.Val - leaf.LayoutPos;
                        double leafScale = Math.Max(0.05, leaf.Scale.Val);
                        double leafOpacity = InkeysCurveMath.Clamp01(leaf.Opacity.Val);

                        leaf.Element.Opacity = leafOpacity;
                        if (Math.Abs(delta) > Epsilon || Math.Abs(leafScale - 1.0) > Epsilon)
                        {
                            ApplyLeafTransform(leaf, delta, leafScale, vertical);
                        }
                        else if (leaf.Element.RenderTransform != null && !ReferenceEquals(leaf.Element.RenderTransform, Transform.Identity))
                        {
                            leaf.Element.RenderTransform = Transform.Identity;
                        }
                    }
                }
            }
        }

        private void SettleAllTracksToTarget()
        {
            bool vertical = _vertical;

            if (_headElement != null)
            {
                double finalLead = _headTargetHasPredecessor ? DefaultGapDip : 0.0;
                _headBaseLeadGap = finalLead;
                _headLeadGap.SetDirect(finalLead);
                _headElement.Margin = BuildLeadOnlyMargin(_headBaseMargin, finalLead, vertical);
                Panel.SetZIndex(_headElement, HeadZIndex);
            }

            // 终态根子项前导间距：第一个可见根子项为 0，其余为 3px（严格非负、干净无残余）
            bool seenVisible = false;
            if (_rootPanel != null)
            {
                foreach (var child in _rootPanel.Children.OfType<FrameworkElement>())
                {
                    if (ReferenceEquals(child, _headElement))
                    {
                        double lead = seenVisible ? DefaultGapDip : 0.0;
                        _headBaseLeadGap = lead;
                        _headLeadGap.SetDirect(lead);
                        child.Margin = BuildLeadOnlyMargin(_headBaseMargin, lead, vertical);
                        seenVisible = true;
                    }
                    else if (child is Border b && _segmentMap.TryGetValue(b, out var seg))
                    {
                        double lead = (seg.TargetVisible && seenVisible) ? DefaultGapDip : 0.0;
                        seg.BaseLeadGap = lead;
                        seg.BaseMargin = BuildLeadOnlyMargin(seg.BaseMargin, lead, vertical);
                        if (seg.TargetVisible) seenVisible = true;
                    }
                }
            }

            for (int i = 0; i < _segments.Count; i++)
            {
                var seg = _segments[i];
                RestoreSegmentToCleanState(seg, keepCurrentVisibility: false);
            }

            SetRootAnimatedTextHinting(false);
        }

        private void RestoreSegmentToCleanState(SegmentTrack seg, bool keepCurrentVisibility)
        {
            bool vertical = _vertical;

            if (!seg.IsSeparate)
            {
                seg.Border.ClearValue(vertical ? FrameworkElement.HeightProperty : FrameworkElement.WidthProperty);
            }

            RestoreSegmentMinSize(seg);
            RestoreSegmentSurfaceOpacity(seg);
            seg.Border.ClipToBounds = false;
            seg.Border.Opacity = 1.0;
            seg.Border.RenderTransform = Transform.Identity;
            seg.Border.Margin = seg.BaseMargin;
            Panel.SetZIndex(seg.Border, 0);

            if (seg.ContentPanel != null)
            {
                seg.ContentPanel.RenderTransform = Transform.Identity;
            }

            for (int j = 0; j < seg.Leaves.Count; j++)
            {
                var leaf = seg.Leaves[j];
                RestoreLeafMarginForLayout(leaf);
                leaf.Element.Opacity = 1.0;
                leaf.Element.RenderTransform = Transform.Identity;
                leaf.Element.IsHitTestVisible = true;
                Panel.SetZIndex(leaf.Element, 0);

                if (!keepCurrentVisibility)
                {
                    leaf.Element.Visibility = leaf.TargetVisible ? Visibility.Visible : Visibility.Collapsed;
                }

                leaf.IsHiding = false;
                leaf.IsEntering = false;
                leaf.WasVisible = leaf.Element.Visibility == Visibility.Visible;
                leaf.VisualPos.SetDirect(leaf.LayoutPos);
                leaf.Opacity.SetDirect(leaf.WasVisible ? 1.0 : 0.0);
                leaf.Scale.SetDirect(leaf.WasVisible ? 1.0 : HiddenStartScale);
            }

            if (!keepCurrentVisibility)
            {
                CollapseEmptyGroups(seg);
                seg.Border.Visibility = seg.TargetVisible ? Visibility.Visible : Visibility.Collapsed;
            }

            seg.IsHiding = false;
            seg.WasVisible = seg.Border.Visibility == Visibility.Visible;
            seg.Extent.SetDirect(seg.WasVisible ? seg.TargetExtent : 0.0);
            seg.LeadGap.SetDirect(seg.WasVisible ? seg.BaseLeadGap : 0.0);
            seg.Opacity.SetDirect(seg.WasVisible ? 1.0 : 0.0);
            seg.Scale.SetDirect(seg.WasVisible ? 1.0 : HiddenStartScale);
        }

        private void SetRootAnimatedTextHinting(bool animated)
        {
            if (_rootPanel == null) return;
            var mode = animated ? TextHintingMode.Animated : TextHintingMode.Auto;
            if (TextOptions.GetTextHintingMode(_rootPanel) != mode)
            {
                TextOptions.SetTextHintingMode(_rootPanel, mode);
            }

            // WPF 的 TextOptions.TextHintingMode 不走 DependencyProperty 继承：
            // 必须直接写到各按钮内部的 TextBlock，才能在逐帧 CompositionTarget.Rendering 位移期间
            // 关闭字形像素网格对齐（消除左侧水平字干闪烁与上方垂直基线 ±1px 剧烈跳动）。
            for (int i = 0; i < _segments.Count; i++)
            {
                var leaves = _segments[i].Leaves;
                for (int j = 0; j < leaves.Count; j++)
                {
                    var leaf = leaves[j];
                    if (leaf.TextBlocks.Count == 0)
                    {
                        CollectTextBlocks(leaf.Element, leaf.TextBlocks);
                    }
                    for (int k = 0; k < leaf.TextBlocks.Count; k++)
                    {
                        var tb = leaf.TextBlocks[k];
                        if (TextOptions.GetTextHintingMode(tb) != mode)
                        {
                            TextOptions.SetTextHintingMode(tb, mode);
                        }
                    }
                }
            }
        }

        private static void CollectTextBlocks(DependencyObject root, List<TextBlock> results)
        {
            if (root == null) return;
            if (root is Controls.ToolbarImageButton btn && btn.LabelTextBlockControl != null)
            {
                results.Add(btn.LabelTextBlockControl);
                return;
            }
            if (root is TextBlock tb)
            {
                results.Add(tb);
                return;
            }
            int count = VisualTreeHelper.GetChildrenCount(root);
            for (int i = 0; i < count; i++)
            {
                CollectTextBlocks(VisualTreeHelper.GetChild(root, i), results);
            }
        }

        private void RestoreHeadToCleanState()
        {
            if (_headElement == null) return;
            _headElement.Margin = BuildLeadOnlyMargin(_headBaseMargin, _headBaseLeadGap, _vertical);
            Panel.SetZIndex(_headElement, HeadZIndex);
        }

        // ─────────────────────────── 胶囊叶子动效配置 ───────────────────────────

        private void ConfigureCapsuleLeavesMotion(
            SegmentTrack seg,
            bool vertical,
            bool segTargetVisible,
            bool foldChanged,
            Dictionary<LeafTrack, double> capturedLeafPos,
            InkeysBatchDecision decision)
        {
            double wholeFoldAnchor = GetFoldAnchorInContent(seg);
            double partialFoldAnchor = GetPartialFoldAnchorInContent(seg);

            // 先处理可见/入场叶子，并记录退场叶子
            for (int i = 0; i < seg.Leaves.Count; i++)
            {
                var leaf = seg.Leaves[i];
                if (leaf.TargetVisible)
                {
                    leaf.Element.Visibility = Visibility.Visible;
                    leaf.Element.IsHitTestVisible = true;
                    Panel.SetZIndex(leaf.Element, 0);
                    leaf.IsHiding = false;

                    bool hadPriorPos = capturedLeafPos.TryGetValue(leaf, out double priorPos);
                    if (leaf.WasVisible || (hadPriorPos && leaf.Opacity.Val > 0.02))
                    {
                        // 留在场内或中途反向入场：从当前位置/透明度/缩放无缝衔接
                        double startPos = hadPriorPos ? priorPos : leaf.LayoutPos;
                        double startOp = leaf.Opacity.IsActive ? leaf.Opacity.Val : (leaf.WasVisible ? leaf.Element.Opacity : 0.0);
                        double startSc = leaf.Scale.IsActive ? leaf.Scale.Val : (leaf.WasVisible ? 1.0 : HiddenStartScale);

                        leaf.VisualPos.SetDirect(startPos);
                        leaf.VisualPos.SetTarget(leaf.LayoutPos, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                        leaf.Opacity.SetDirect(startOp);
                        leaf.Opacity.SetTarget(1.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);

                        leaf.Scale.SetDirect(startSc);
                        leaf.Scale.SetTarget(1.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);
                    }
                    else
                    {
                        // 全新入场：
                        // - 整段从收起态展开（含点击拖拽把手展开）：所有组件从拖动把手飞出到各自槽位；
                        // - 自定义排序下点击把手导致段内局部展开：隐藏项同样从靠近拖动把手的一端展开；
                        // - 模式切换（如鼠标→批注）：从紧邻的可见兄弟（默认如“清空”）冒出到各自槽位。
                        double anchorStart;
                        if (!seg.WasVisible)
                        {
                            anchorStart = wholeFoldAnchor;
                        }
                        else if (foldChanged)
                        {
                            anchorStart = partialFoldAnchor;
                        }
                        else
                        {
                            anchorStart = ResolveEnteringAnchorPos(seg, i, capturedLeafPos);
                        }

                        leaf.VisualPos.SetDirect(anchorStart);
                        leaf.VisualPos.SetTarget(leaf.LayoutPos, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);

                        leaf.Opacity.SetDirect(0.0);
                        leaf.Opacity.SetTarget(1.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);

                        leaf.Scale.SetDirect(HiddenStartScale);
                        leaf.Scale.SetTarget(1.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);
                    }
                }
                else
                {
                    bool wasAlive = leaf.WasVisible || (capturedLeafPos.ContainsKey(leaf) && leaf.Opacity.Val > 0.02);
                    if (!wasAlive)
                    {
                        leaf.Element.Visibility = Visibility.Collapsed;
                        leaf.IsHiding = false;
                        leaf.VisualPos.SetDirect(0.0);
                        leaf.Opacity.SetDirect(0.0);
                        leaf.Scale.SetDirect(HiddenStartScale);
                        continue;
                    }

                    double startPos = capturedLeafPos.TryGetValue(leaf, out double p) ? p : leaf.LayoutPos;
                    double startOp = leaf.Opacity.IsActive ? leaf.Opacity.Val : leaf.Element.Opacity;
                    double startSc = leaf.Scale.IsActive ? leaf.Scale.Val : 1.0;

                    leaf.Element.Visibility = Visibility.Visible;
                    leaf.Element.IsHitTestVisible = false;
                    Panel.SetZIndex(leaf.Element, ExitingItemZIndex);
                    leaf.IsHiding = true;

                    if (segTargetVisible)
                    {
                        // 局部退场：施加零占位负边距，使其在 StackPanel 中不占空间；
                        // 点击拖拽把手触发的局部收纳滑向拖动把手一侧，模式切换则滑回相邻可见组件。
                        ApplyZeroFootprintMargin(leaf, vertical);
                        leaf.LayoutPos = ComputeExitingSlotOrigin(seg, i);
                        double anchorTarget = foldChanged
                            ? partialFoldAnchor
                            : ResolveExitingAnchorPos(seg, i);

                        leaf.VisualPos.SetDirect(startPos);
                        leaf.VisualPos.SetTarget(anchorTarget, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);
                    }
                    else
                    {
                        // 整段收起（点击拖拽把手收纳等）：保持原有布局槽不变，
                        // 所有组件沿主轴同步滑向拖动把手位置并淡出（对齐 Inkeys foldAnchor 轨迹）。
                        RestoreLeafMarginForLayout(leaf);
                        leaf.LayoutPos = startPos;
                        leaf.VisualPos.SetDirect(startPos);
                        leaf.VisualPos.SetTarget(wholeFoldAnchor, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);
                    }

                    leaf.Opacity.SetDirect(startOp);
                    leaf.Opacity.SetTarget(0.0, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.OpacityCurve);

                    leaf.Scale.SetDirect(startSc);
                    leaf.Scale.SetTarget(HiddenStartScale, decision.Duration, forceRestart: decision.ForceRestart, curveSpec: decision.ValueCurve);
                }
            }

            // 仍有退场叶子存活的分组面板不能提前折叠，否则会把正在退场的按钮直接切掉
            CollapseEmptyGroupsKeepingHiding(seg);
        }

        private bool IsSegmentBeforeHead(SegmentTrack seg)
        {
            if (_rootPanel == null || _headElement == null || seg?.Border == null)
                return _headAtEnd;

            int headIdx = _rootPanel.Children.IndexOf(_headElement);
            int segIdx = _rootPanel.Children.IndexOf(seg.Border);
            if (headIdx >= 0 && segIdx >= 0)
                return segIdx < headIdx;

            return _headAtEnd;
        }

        /// <summary>
        /// 整段收拢进把手 / 从把手展开时，叶子在 ContentPanel 局部坐标里的收敛锚点：
        /// - 段在把手后侧（右/下）：取 -FoldHandleTuckDip（越过段起点缩进把手后方）；
        /// - 段在把手前侧（左/上）：因外层居中跟随随段跨度同步右/下移，由代数消去律知
        ///   x_screen(w) = (H - W(1-w)) + [(1-w)*start + w*(+FoldHandleTuckDip)] = H - (1-w)*(W-start) + w*FoldHandleTuckDip，
        ///   同样精确线性汇聚到把手内部并从把手内部扇出。
        /// </summary>
        private double GetFoldAnchorInContent(SegmentTrack seg)
            => IsSegmentBeforeHead(seg) ? FoldHandleTuckDip : -FoldHandleTuckDip;

        /// <summary>自定义排序下点击把手导致段内仅部分组件收起/展开时，靠近拖动把手一侧的内容边缘坐标。</summary>
        private double GetPartialFoldAnchorInContent(SegmentTrack seg)
            => IsSegmentBeforeHead(seg) ? Math.Max(0.0, seg.LastMeasuredContentExtent) : 0.0;

        private double ResolveEnteringAnchorPos(
            SegmentTrack seg,
            int index,
            Dictionary<LeafTrack, double> capturedLeafPos)
        {
            // 模式切换：优先朝拖动把手一侧寻找最近旧可见邻居（默认左把手看左邻如“清空”，
            // 镜像右把手看右邻仍对应同一逻辑邻居），找不到再看另一侧，支持任意自定义排序。
            bool preferAfter = IsSegmentBeforeHead(seg);
            if (preferAfter)
            {
                for (int j = index + 1; j < seg.Leaves.Count; j++)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.WasVisible && capturedLeafPos.TryGetValue(neighbor, out double pos))
                        return pos;
                }
                for (int j = index - 1; j >= 0; j--)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.WasVisible && capturedLeafPos.TryGetValue(neighbor, out double pos))
                        return pos;
                }
            }
            else
            {
                for (int j = index - 1; j >= 0; j--)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.WasVisible && capturedLeafPos.TryGetValue(neighbor, out double pos))
                        return pos;
                }
                for (int j = index + 1; j < seg.Leaves.Count; j++)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.WasVisible && capturedLeafPos.TryGetValue(neighbor, out double pos))
                        return pos;
                }
            }

            return GetFoldAnchorInContent(seg);
        }

        private double ResolveExitingAnchorPos(SegmentTrack seg, int index)
        {
            // 模式切换退场：优先滑回靠近拖动把手一侧的最近留场邻居，次选另一侧，最后退回把手锚点。
            bool preferAfter = IsSegmentBeforeHead(seg);
            if (preferAfter)
            {
                for (int j = index + 1; j < seg.Leaves.Count; j++)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.TargetVisible) return neighbor.LayoutPos;
                }
                for (int j = index - 1; j >= 0; j--)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.TargetVisible) return neighbor.LayoutPos;
                }
            }
            else
            {
                for (int j = index - 1; j >= 0; j--)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.TargetVisible) return neighbor.LayoutPos;
                }
                for (int j = index + 1; j < seg.Leaves.Count; j++)
                {
                    var neighbor = seg.Leaves[j];
                    if (neighbor.TargetVisible) return neighbor.LayoutPos;
                }
            }

            return GetFoldAnchorInContent(seg);
        }

        private static double ComputeExitingSlotOrigin(SegmentTrack seg, int exitingIndex)
        {
            // 在 StackPanel 中，零占位元素会被安排在“前一个可见元素的末尾”位置。
            for (int j = exitingIndex + 1; j < seg.Leaves.Count; j++)
            {
                if (seg.Leaves[j].TargetVisible)
                {
                    return seg.Leaves[j].LayoutPos;
                }
            }
            for (int j = exitingIndex - 1; j >= 0; j--)
            {
                if (seg.Leaves[j].TargetVisible)
                {
                    return seg.Leaves[j].LayoutPos + seg.Leaves[j].NaturalExtent;
                }
            }
            return 0.0;
        }

        private void ApplyZeroFootprintMargin(LeafTrack leaf, bool vertical)
        {
            if (leaf.NaturalExtent <= 0.5)
            {
                RestoreLeafMarginForLayout(leaf);
                leaf.Element.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                double measured = vertical ? leaf.Element.DesiredSize.Height : leaf.Element.DesiredSize.Width;
                if (double.IsFinite(measured) && measured > 0.5)
                {
                    leaf.NaturalExtent = measured;
                }
            }

            double totalExtent = Math.Max(0.0, leaf.NaturalExtent);
            var bm = leaf.BaseMargin;
            if (vertical)
            {
                double contentExtent = Math.Max(0.0, totalExtent - bm.Top - bm.Bottom);
                leaf.Element.Margin = new Thickness(bm.Left, bm.Top, bm.Right, -(contentExtent + bm.Top));
            }
            else
            {
                double contentExtent = Math.Max(0.0, totalExtent - bm.Left - bm.Right);
                leaf.Element.Margin = new Thickness(bm.Left, bm.Top, -(contentExtent + bm.Left), bm.Bottom);
            }
            leaf.UsingZeroFootprint = true;
        }

        private static void RestoreLeafMarginForLayout(LeafTrack leaf)
        {
            if (!leaf.UsingZeroFootprint) return;
            leaf.Element.Margin = leaf.BaseMargin;
            leaf.UsingZeroFootprint = false;
        }

        // ─────────────────────────── 结构发现与布局测量 ───────────────────────────

        private void EnsureTrackedStructure(Panel rootPanel, bool vertical, bool forceRefresh = false)
        {
            var currentBorders = new List<Border>();
            FrameworkElement head = null;

            foreach (var child in rootPanel.Children.OfType<FrameworkElement>())
            {
                if (child is Border border && border.Tag as string == ToolbarRegistry.ContentBorderTag)
                {
                    currentBorders.Add(border);
                }
                else if (IsDragHandle(child))
                {
                    head = child;
                }
            }

            bool structureMatches = !forceRefresh
                && ReferenceEquals(_headElement, head)
                && _segments.Count == currentBorders.Count;
            if (structureMatches)
            {
                for (int i = 0; i < currentBorders.Count; i++)
                {
                    if (!ReferenceEquals(_segments[i].Border, currentBorders[i]))
                    {
                        structureMatches = false;
                        break;
                    }
                }
            }

            if (structureMatches) return;

            // 结构已变化（首次装配或换边/重建）：保留已有分段状态（换边只改变顺序），新增缺失项
            var oldSegmentMap = new Dictionary<Border, SegmentTrack>(_segmentMap);
            var oldLeafMap = new Dictionary<FrameworkElement, LeafTrack>(_leafMap);

            _segments.Clear();
            _segmentMap.Clear();
            _leafMap.Clear();

            _headElement = head;
            if (_headElement != null)
            {
                _headBaseMargin = SanitizeNonNegativeMargin(_headElement.Margin);
                _headBaseLeadGap = GetAxisLead(_headBaseMargin, vertical);
                Panel.SetZIndex(_headElement, HeadZIndex);
            }

            foreach (var border in currentBorders)
            {
                if (!oldSegmentMap.TryGetValue(border, out var seg))
                {
                    seg = new SegmentTrack
                    {
                        Border = border,
                        ContentPanel = FindContentPanel(border),
                        IsSeparate = ToolbarRegistry.GetSeparateSegment(border),
                        BaseMargin = SanitizeNonNegativeMargin(border.Margin)
                    };
                    seg.BaseLeadGap = GetAxisLead(seg.BaseMargin, vertical);
                    seg.TargetVisible = border.Visibility == Visibility.Visible;
                    seg.WasVisible = seg.TargetVisible;
                }
                else
                {
                    seg.ContentPanel = FindContentPanel(border);
                }

                seg.GroupContainers.Clear();
                seg.Leaves.Clear();
                if (seg.ContentPanel != null)
                {
                    CollectGroupsAndLeaves(seg, seg.ContentPanel, oldLeafMap);
                }

                _segments.Add(seg);
                _segmentMap[border] = seg;
            }
        }

        private void CollectGroupsAndLeaves(
            SegmentTrack seg,
            Panel panel,
            Dictionary<FrameworkElement, LeafTrack> oldLeafMap)
        {
            foreach (var child in panel.Children.OfType<FrameworkElement>())
            {
                if (child.Tag as string == ToolbarRegistry.InjectedTag)
                {
                    if (child is Panel groupPanel)
                    {
                        CollectGroupsAndLeaves(seg, groupPanel, oldLeafMap);
                        // 后序添加分组面板，折叠空组时由内向外收敛
                        seg.GroupContainers.Add(groupPanel);
                    }
                    else
                    {
                        if (!oldLeafMap.TryGetValue(child, out var leaf))
                        {
                            leaf = new LeafTrack
                            {
                                Element = child,
                                Segment = seg,
                                BaseMargin = SanitizeNonNegativeMargin(child.Margin),
                                BaseMarginCaptured = true,
                                TargetVisible = child.Visibility == Visibility.Visible,
                                WasVisible = child.Visibility == Visibility.Visible
                            };
                        }
                        else
                        {
                            leaf.Segment = seg;
                            if (!leaf.BaseMarginCaptured)
                            {
                                leaf.BaseMargin = SanitizeNonNegativeMargin(child.Margin);
                                leaf.BaseMarginCaptured = true;
                            }
                        }

                        seg.Leaves.Add(leaf);
                        _leafMap[child] = leaf;
                    }
                }
                else if (child is Panel otherPanel)
                {
                    CollectGroupsAndLeaves(seg, otherPanel, oldLeafMap);
                }
            }
        }

        private void RefreshBaseMarginsFromRoot()
        {
            if (_rootPanel == null) return;
            EnsureTrackedStructure(_rootPanel, _vertical, forceRefresh: true);

            foreach (var child in _rootPanel.Children.OfType<FrameworkElement>())
            {
                if (ReferenceEquals(child, _headElement))
                {
                    _headBaseMargin = SanitizeNonNegativeMargin(child.Margin);
                    _headBaseLeadGap = GetAxisLead(_headBaseMargin, _vertical);
                    Panel.SetZIndex(child, HeadZIndex);
                }
                else if (child is Border border && _segmentMap.TryGetValue(border, out var seg))
                {
                    seg.BaseMargin = SanitizeNonNegativeMargin(border.Margin);
                    seg.BaseLeadGap = GetAxisLead(seg.BaseMargin, _vertical);
                }
            }
        }

        private void UpdateSideSwitchSecondHalfLeadTargets()
        {
            if (_rootPanel == null) return;
            double remaining = Math.Max(0.05, _batch.Timeline.RemainingDuration);
            var secondCurve = InkeysCurveSpec.Single(InkeysCurve.EaseOutBack);
            var secondOpacityCurve = InkeysCurveSpec.Single(InkeysCurve.EaseOutSine);

            bool seenVisible = false;
            foreach (var child in _rootPanel.Children.OfType<FrameworkElement>())
            {
                if (ReferenceEquals(child, _headElement))
                {
                    double targetLead = seenVisible ? DefaultGapDip : 0.0;
                    _headBaseLeadGap = targetLead;
                    _headTargetHasPredecessor = seenVisible;
                    _headLeadGap.SetDirect(0.0);
                    _headLeadGap.SetTarget(targetLead, remaining, forceRestart: true, curveSpec: secondCurve);
                    seenVisible = true;
                }
                else if (child is Border border && _segmentMap.TryGetValue(border, out var seg))
                {
                    if (!seg.TargetVisible) continue;
                    double targetLead = seenVisible ? DefaultGapDip : 0.0;
                    seg.BaseLeadGap = targetLead;
                    seg.BaseMargin = BuildLeadOnlyMargin(seg.BaseMargin, targetLead, _vertical);
                    seg.LeadGap.SetDirect(0.0);
                    seg.LeadGap.SetTarget(targetLead, remaining, forceRestart: true, curveSpec: secondCurve);

                    // 换边后半程：按换边后新的 ContentPanel 顺序重算槽位，所有组件从拖动把手飞出到新槽位
                    if (!seg.IsSeparate && seg.ContentPanel != null)
                    {
                        seg.ContentPanel.InvalidateMeasure();
                        seg.ContentPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                        ComputeTargetLeafLayoutPositions(seg, _vertical);
                        double foldAnchorAfter = GetFoldAnchorInContent(seg);
                        foreach (var leaf in seg.Leaves)
                        {
                            if (leaf.Element.Visibility != Visibility.Visible || !leaf.TargetVisible) continue;
                            leaf.VisualPos.SetDirect(foldAnchorAfter);
                            leaf.VisualPos.SetTarget(leaf.LayoutPos, remaining, forceRestart: true, curveSpec: secondCurve);
                            leaf.Opacity.SetDirect(0.0);
                            leaf.Opacity.SetTarget(1.0, remaining, forceRestart: true, curveSpec: secondOpacityCurve);
                            leaf.Scale.SetDirect(HiddenStartScale);
                            leaf.Scale.SetTarget(1.0, remaining, forceRestart: true, curveSpec: secondCurve);
                        }
                    }

                    seenVisible = true;
                }
            }
        }

        private void EvaluateContainerTargets(
            Panel panel,
            Dictionary<string, bool> context,
            bool ancestorsHidden,
            string activeToolMode,
            int activePenType,
            Dictionary<LeafTrack, bool> results,
            ref bool anyVisible)
        {
            if (panel == null) return;

            foreach (var child in panel.Children.OfType<FrameworkElement>())
            {
                if (child.Tag as string == ToolbarRegistry.InjectedTag)
                {
                    var ruleset = ToolbarRegistry.GetHidingRuleset(child);
                    bool shouldHide = ancestorsHidden
                                      || (ruleset != null && ToolbarRegistry.EvaluateRuleset(ruleset, context))
                                      || Controls.Toolbar.ToolGroupViewProperties.ShouldHideTemporaryView(
                                          child, activeToolMode, activePenType);

                    if (child is Panel groupPanel)
                    {
                        EvaluateContainerTargets(
                            groupPanel, context, shouldHide, activeToolMode, activePenType, results, ref anyVisible);
                    }
                    else if (_leafMap.TryGetValue(child, out var leaf))
                    {
                        bool vis = !shouldHide;
                        results[leaf] = vis;
                        if (vis) anyVisible = true;
                    }
                }
                else if (child is Panel otherPanel)
                {
                    EvaluateContainerTargets(
                        otherPanel, context, ancestorsHidden, activeToolMode, activePenType, results, ref anyVisible);
                }
            }
        }

        private void CaptureLeafPositionsInContentPanel(
            SegmentTrack seg,
            bool vertical,
            Dictionary<LeafTrack, double> captured)
        {
            if (seg.ContentPanel == null) return;

            double cursor = 0.0;
            WalkCapturePositions(seg.ContentPanel, vertical, ref cursor, captured);
        }

        private void WalkCapturePositions(
            Panel panel,
            bool vertical,
            ref double cursor,
            Dictionary<LeafTrack, double> captured)
        {
            foreach (var child in panel.Children.OfType<FrameworkElement>())
            {
                if (child.Visibility != Visibility.Visible) continue;

                if (child is Panel subPanel && child.Tag as string == ToolbarRegistry.InjectedTag)
                {
                    WalkCapturePositions(subPanel, vertical, ref cursor, captured);
                    continue;
                }

                if (_leafMap.TryGetValue(child, out var leaf))
                {
                    double posNow = leaf.VisualPos.IsActive ? leaf.VisualPos.Val : cursor;
                    captured[leaf] = posNow;

                    if (!leaf.UsingZeroFootprint)
                    {
                        double ext = MeasureLeafExtent(leaf, vertical);
                        if (ext > 0.5) leaf.NaturalExtent = ext;
                        cursor += ext;
                    }
                }
            }
        }

        private void ComputeTargetLeafLayoutPositions(SegmentTrack seg, bool vertical)
        {
            if (seg.ContentPanel == null) return;
            double cursor = 0.0;
            WalkComputeTargetPositions(seg.ContentPanel, vertical, ref cursor);
        }

        private void WalkComputeTargetPositions(Panel panel, bool vertical, ref double cursor)
        {
            foreach (var child in panel.Children.OfType<FrameworkElement>())
            {
                if (child.Visibility != Visibility.Visible) continue;

                if (child is Panel subPanel && child.Tag as string == ToolbarRegistry.InjectedTag)
                {
                    WalkComputeTargetPositions(subPanel, vertical, ref cursor);
                    continue;
                }

                if (_leafMap.TryGetValue(child, out var leaf))
                {
                    leaf.LayoutPos = cursor;
                    double ext = MeasureLeafExtent(leaf, vertical);
                    if (ext > 0.5) leaf.NaturalExtent = ext;
                    cursor += ext;
                }
            }
        }

        private static double MeasureLeafExtent(LeafTrack leaf, bool vertical)
        {
            var el = leaf.Element;
            double d = vertical ? el.DesiredSize.Height : el.DesiredSize.Width;
            if (!double.IsFinite(d) || d <= 0.5)
            {
                el.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                d = vertical ? el.DesiredSize.Height : el.DesiredSize.Width;
            }
            if (!double.IsFinite(d) || d <= 0.5)
            {
                d = vertical ? el.ActualHeight : el.ActualWidth;
            }
            return double.IsFinite(d) && d > 0.0 ? d : 0.0;
        }

        private double ComputeCurrentVisualTotalExtent(bool vertical)
        {
            double total = _headElement != null ? MeasureHeadExtent(vertical) : 0.0;
            total += _headLeadGap.IsActive
                ? Math.Max(0.0, _headLeadGap.Val)
                : (_headElement != null ? GetAxisLead(_headElement.Margin, vertical) : 0.0);

            foreach (var seg in _segments)
            {
                if (seg.Border.Visibility != Visibility.Visible) continue;
                double ext = seg.Extent.IsActive ? Math.Max(0.0, seg.Extent.Val) : MeasureSegmentCurrentExtent(seg, vertical);
                double lead = seg.LeadGap.IsActive ? Math.Max(0.0, seg.LeadGap.Val) : GetAxisLead(seg.Border.Margin, vertical);
                total += ext + lead;
            }

            return total;
        }

        private double MeasureHeadExtent(bool vertical)
        {
            if (_headElement == null) return 0.0;
            double v = vertical ? _headElement.ActualHeight : _headElement.ActualWidth;
            if (!double.IsFinite(v) || v <= 0.5)
            {
                v = vertical ? _headElement.DesiredSize.Height : _headElement.DesiredSize.Width;
            }
            if (!double.IsFinite(v) || v <= 0.5)
            {
                v = vertical ? _headElement.Height : _headElement.Width;
            }
            return double.IsFinite(v) && v > 0.5 ? v : DefaultSquareExtentDip;
        }

        private static double MeasureSegmentCurrentExtent(SegmentTrack seg, bool vertical)
        {
            var b = seg.Border;
            double explicitVal = vertical ? b.Height : b.Width;
            if (!seg.IsSeparate && double.IsFinite(explicitVal) && explicitVal >= 0.0)
            {
                return explicitVal;
            }

            double actual = vertical ? b.ActualHeight : b.ActualWidth;
            if (double.IsFinite(actual) && actual > 0.5) return actual;

            return MeasureSegmentNaturalExtent(seg, vertical);
        }

        private static double MeasureSegmentNaturalExtent(SegmentTrack seg, bool vertical)
        {
            var b = seg.Border;
            double savedExplicit = vertical ? b.Height : b.Width;
            if (!seg.IsSeparate && !double.IsNaN(savedExplicit))
            {
                b.ClearValue(vertical ? FrameworkElement.HeightProperty : FrameworkElement.WidthProperty);
            }

            b.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double desiredWithMargin = vertical ? b.DesiredSize.Height : b.DesiredSize.Width;
            double marginSpan = vertical ? (b.Margin.Top + b.Margin.Bottom) : (b.Margin.Left + b.Margin.Right);
            double extent = desiredWithMargin - marginSpan;

            if (!seg.IsSeparate && !double.IsNaN(savedExplicit))
            {
                if (vertical) b.Height = savedExplicit;
                else b.Width = savedExplicit;
            }

            if (!double.IsFinite(extent) || extent <= 0.5)
            {
                extent = seg.IsSeparate ? DefaultSquareExtentDip : 0.0;
            }
            return extent;
        }

        private static double MeasureContentPanelNaturalExtent(SegmentTrack seg, bool vertical)
        {
            if (seg.ContentPanel == null) return seg.NaturalExtent;
            seg.ContentPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            double v = vertical ? seg.ContentPanel.DesiredSize.Height : seg.ContentPanel.DesiredSize.Width;
            double chrome = vertical
                ? seg.Border.Padding.Top + seg.Border.Padding.Bottom + seg.Border.BorderThickness.Top + seg.Border.BorderThickness.Bottom
                : seg.Border.Padding.Left + seg.Border.Padding.Right + seg.Border.BorderThickness.Left + seg.Border.BorderThickness.Right;
            return double.IsFinite(v) && v > 0.5 ? v + chrome : seg.NaturalExtent;
        }

        private static void MeasureRootUnconstrained(Panel rootPanel)
        {
            try
            {
                rootPanel.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            }
            catch
            {
                // 视觉树未就绪时忽略
            }
        }

        private void PrepareSegmentForMotion(SegmentTrack seg, bool vertical)
        {
            if (!seg.SavedMinCaptured)
            {
                seg.SavedMinWidth = seg.Border.MinWidth;
                seg.SavedMinHeight = seg.Border.MinHeight;
                seg.SavedMinCaptured = true;
            }

            if (!seg.IsSeparate)
            {
                if (vertical) seg.Border.MinHeight = 0.0;
                else seg.Border.MinWidth = 0.0;
                seg.Border.ClipToBounds = true;
            }
        }

        private static void RestoreSegmentMinSize(SegmentTrack seg)
        {
            if (!seg.SavedMinCaptured) return;
            seg.Border.MinWidth = seg.SavedMinWidth;
            seg.Border.MinHeight = seg.SavedMinHeight;
        }

        private static void CollapseEmptyGroups(SegmentTrack seg)
        {
            for (int i = 0; i < seg.GroupContainers.Count; i++)
            {
                var group = seg.GroupContainers[i];
                bool anyVisible = false;
                foreach (var child in group.Children.OfType<FrameworkElement>())
                {
                    if (child.Visibility == Visibility.Visible)
                    {
                        anyVisible = true;
                        break;
                    }
                }
                group.Visibility = anyVisible ? Visibility.Visible : Visibility.Collapsed;
            }
        }

        private static void CollapseEmptyGroupsKeepingHiding(SegmentTrack seg)
        {
            // 与 CollapseEmptyGroups 逻辑一致：退场中的叶子依然保持 Visibility.Visible，因此其所在分组自然保持 Visible
            CollapseEmptyGroups(seg);
        }

        private void UpdateExpandedExtentCache(double? knownTotal = null)
        {
            if (_collapsedByUser) return;

            double total = knownTotal ?? ComputeCurrentVisualTotalExtent(_vertical);
            if (!double.IsFinite(total) || total <= 0.5) return;

            double headExt = MeasureHeadExtent(_vertical);
            if (total > headExt + 1.0)
            {
                LastExpandedTotalExtent = total;
                LastExpandedContentExtent = Math.Max(0.0, total - headExt);
            }
            if (total > MaximumPossibleExtent)
            {
                MaximumPossibleExtent = total;
            }
        }

        // ─────────────────────────── Transform / Margin / Surface Opacity 工具 ───────────────────────────

        private static void ApplySegmentSurfaceOpacity(SegmentTrack seg, double factor)
        {
            factor = InkeysCurveMath.Clamp01(factor);
            if (!seg.SurfaceOpacityActive)
            {
                object localBg = seg.Border.ReadLocalValue(Border.BackgroundProperty);
                seg.BackgroundWasLocal = localBg is Brush;
                seg.SavedLocalBackground = seg.BackgroundWasLocal ? (Brush)localBg : null;
                if (seg.Border.Background is Brush bg)
                {
                    seg.BaseBackgroundOpacity = bg.Opacity;
                    seg.AnimatedBackground = bg.CloneCurrentValue();
                    seg.Border.Background = seg.AnimatedBackground;
                }
                else
                {
                    seg.AnimatedBackground = null;
                }

                object localBorder = seg.Border.ReadLocalValue(Border.BorderBrushProperty);
                seg.BorderBrushWasLocal = localBorder is Brush;
                seg.SavedLocalBorderBrush = seg.BorderBrushWasLocal ? (Brush)localBorder : null;
                if (seg.Border.BorderBrush is Brush bb)
                {
                    seg.BaseBorderBrushOpacity = bb.Opacity;
                    seg.AnimatedBorderBrush = bb.CloneCurrentValue();
                    seg.Border.BorderBrush = seg.AnimatedBorderBrush;
                }
                else
                {
                    seg.AnimatedBorderBrush = null;
                }

                seg.SurfaceOpacityActive = true;
            }

            if (seg.AnimatedBackground != null)
            {
                seg.AnimatedBackground.Opacity = seg.BaseBackgroundOpacity * factor;
            }
            if (seg.AnimatedBorderBrush != null)
            {
                seg.AnimatedBorderBrush.Opacity = seg.BaseBorderBrushOpacity * factor;
            }
        }

        private static void RestoreSegmentSurfaceOpacity(SegmentTrack seg)
        {
            if (!seg.SurfaceOpacityActive) return;

            if (seg.AnimatedBackground != null)
            {
                if (seg.BackgroundWasLocal)
                {
                    seg.Border.Background = seg.SavedLocalBackground;
                }
                else
                {
                    seg.Border.SetResourceReference(Border.BackgroundProperty, "FloatingBarBackgroundBrush");
                }
            }

            if (seg.AnimatedBorderBrush != null)
            {
                if (seg.BorderBrushWasLocal)
                {
                    seg.Border.BorderBrush = seg.SavedLocalBorderBrush;
                }
                else
                {
                    string key = MainWindow.Settings?.Appearance?.FloatingBarBorderColorMode == 1
                        ? "FloatingBarBackgroundBrush"
                        : "FloatingBarBorderBrush";
                    seg.Border.SetResourceReference(Border.BorderBrushProperty, key);
                }
            }

            seg.SurfaceOpacityActive = false;
            seg.SavedLocalBackground = null;
            seg.AnimatedBackground = null;
            seg.SavedLocalBorderBrush = null;
            seg.AnimatedBorderBrush = null;
        }

        private static void ApplySeparateSegmentTransform(SegmentTrack seg, double scale, double tuck, bool vertical)
        {
            bool identity = Math.Abs(scale - 1.0) <= Epsilon && Math.Abs(tuck) <= Epsilon;
            if (identity)
            {
                if (seg.Border.RenderTransform != null && !ReferenceEquals(seg.Border.RenderTransform, Transform.Identity))
                {
                    seg.Border.RenderTransform = Transform.Identity;
                }
                return;
            }

            if (seg.SeparateTransformGroup == null)
            {
                seg.SeparateScaleTransform = new ScaleTransform(1.0, 1.0);
                seg.SeparateTranslateTransform = new TranslateTransform(0.0, 0.0);
                seg.SeparateTransformGroup = new TransformGroup();
                seg.SeparateTransformGroup.Children.Add(seg.SeparateScaleTransform);
                seg.SeparateTransformGroup.Children.Add(seg.SeparateTranslateTransform);
            }

            seg.Border.RenderTransformOrigin = new Point(0.5, 0.5);
            if (!ReferenceEquals(seg.Border.RenderTransform, seg.SeparateTransformGroup))
            {
                seg.Border.RenderTransform = seg.SeparateTransformGroup;
            }

            seg.SeparateScaleTransform.ScaleX = scale;
            seg.SeparateScaleTransform.ScaleY = scale;
            seg.SeparateTranslateTransform.X = vertical ? 0.0 : tuck;
            seg.SeparateTranslateTransform.Y = vertical ? tuck : 0.0;
        }

        private static void ApplyContentPanelSlide(SegmentTrack seg, double slide, bool vertical)
        {
            if (seg.ContentPanel == null) return;

            if (Math.Abs(slide) <= Epsilon)
            {
                if (seg.ContentPanel.RenderTransform != null && !ReferenceEquals(seg.ContentPanel.RenderTransform, Transform.Identity))
                {
                    seg.ContentPanel.RenderTransform = Transform.Identity;
                }
                return;
            }

            if (seg.ContentSlideTransform == null)
            {
                seg.ContentSlideTransform = new TranslateTransform();
            }
            if (!ReferenceEquals(seg.ContentPanel.RenderTransform, seg.ContentSlideTransform))
            {
                seg.ContentPanel.RenderTransform = seg.ContentSlideTransform;
            }

            seg.ContentSlideTransform.X = vertical ? 0.0 : slide;
            seg.ContentSlideTransform.Y = vertical ? slide : 0.0;
        }

        private static void ApplyLeafTransform(LeafTrack leaf, double translateDelta, double scale, bool vertical)
        {
            if (leaf.TransformGroup == null)
            {
                leaf.ScaleTransform = new ScaleTransform(1.0, 1.0);
                leaf.TranslateTransform = new TranslateTransform(0.0, 0.0);
                leaf.TransformGroup = new TransformGroup();
                leaf.TransformGroup.Children.Add(leaf.ScaleTransform);
                leaf.TransformGroup.Children.Add(leaf.TranslateTransform);
            }

            leaf.Element.RenderTransformOrigin = new Point(0.5, 0.5);
            if (!ReferenceEquals(leaf.Element.RenderTransform, leaf.TransformGroup))
            {
                leaf.Element.RenderTransform = leaf.TransformGroup;
            }

            leaf.ScaleTransform.ScaleX = scale;
            leaf.ScaleTransform.ScaleY = scale;
            leaf.TranslateTransform.X = vertical ? 0.0 : translateDelta;
            leaf.TranslateTransform.Y = vertical ? translateDelta : 0.0;
        }

        private static Thickness SanitizeNonNegativeMargin(Thickness m)
            => new Thickness(Math.Max(0.0, m.Left), Math.Max(0.0, m.Top), Math.Max(0.0, m.Right), Math.Max(0.0, m.Bottom));

        private static double GetAxisLead(Thickness m, bool vertical)
            => Math.Max(0.0, vertical ? m.Top : m.Left);

        private static Thickness BuildLeadOnlyMargin(Thickness baseMargin, double lead, bool vertical)
            => vertical
                ? new Thickness(baseMargin.Left, lead, baseMargin.Right, baseMargin.Bottom)
                : new Thickness(lead, baseMargin.Top, baseMargin.Right, baseMargin.Bottom);

        private static Thickness BuildLeadTrailMargin(Thickness baseMargin, double lead, double trail, bool vertical)
            => vertical
                ? new Thickness(baseMargin.Left, lead, baseMargin.Right, trail)
                : new Thickness(lead, baseMargin.Top, trail, baseMargin.Bottom);

        private static StackPanel FindContentPanel(Border border)
        {
            if (border?.Child is StackPanel sp && sp.Tag as string == ToolbarRegistry.ContentPanelTag)
                return sp;
            if (border?.Child is Grid grid)
            {
                foreach (var child in grid.Children.OfType<StackPanel>())
                {
                    if (child.Tag as string == ToolbarRegistry.ContentPanelTag)
                        return child;
                }
            }
            return border?.Child as StackPanel;
        }

        private static bool IsDragHandle(FrameworkElement element)
        {
            if (element is Border border)
            {
                if (border.Name == "BorderFloatingBarMoveControls") return true;
                if (border.Tag as string != ToolbarRegistry.ContentBorderTag)
                {
                    if (border.Child is Image) return true;
                    if (border.Child is StackPanel panel && panel.Children.Count > 0 && panel.Children[0] is Image)
                        return true;
                }
            }
            return false;
        }

        private static bool DetectVertical(Panel rootPanel)
        {
            if (rootPanel is StackPanel sp) return sp.Orientation == Orientation.Vertical;
            if (rootPanel is Ink_Canvas.Controls.SpacingStackPanel spacingPanel)
                return spacingPanel.Orientation == Orientation.Vertical;
            return false;
        }

        private bool DetectHeadAtEnd(Panel rootPanel)
        {
            if (rootPanel == null || _headElement == null) return false;
            int headIdx = -1;
            int lastManagedIdx = -1;
            for (int i = 0; i < rootPanel.Children.Count; i++)
            {
                if (rootPanel.Children[i] is not FrameworkElement fe) continue;
                bool managed = ReferenceEquals(fe, _headElement)
                    || fe.Tag as string == ToolbarRegistry.ContentBorderTag;
                if (!managed) continue;
                lastManagedIdx = i;
                if (ReferenceEquals(fe, _headElement)) headIdx = i;
            }
            return headIdx >= 0 && headIdx == lastManagedIdx && lastManagedIdx > 0;
        }

        private void ClearSideSwitchState(bool invokeCompleted)
        {
            var cb = invokeCompleted ? _sideSwitchOnCompleted : null;
            _isSideSwitching = false;
            _sideSwitchMidpointFired = false;
            _sideSwitchOnMidpoint = null;
            _sideSwitchOnCompleted = null;
            _sideSwitchDriver.SetDirect(1.0);
            if (cb != null)
            {
                try { cb(); } catch { }
            }
        }

        private void RaiseFrameAdvancedSafe()
        {
            try { FrameAdvanced?.Invoke(); } catch { }
        }

        private void RaiseSettledSafe()
        {
            try { Settled?.Invoke(); } catch { }
        }
    }
}
