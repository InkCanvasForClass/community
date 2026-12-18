using Ink_Canvas.Controls.Toolbar.FloatingToolbar;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动栏的落位场景。调用方只声明目标形态，具体的边距、折叠否决和动画节奏由状态机决定。
    /// </summary>
    internal enum FloatingBarPlacement
    {
        /// <summary>收纳：工具栏移出屏幕，两侧只露出展开把手。</summary>
        Folded,

        /// <summary>桌面展开：按工具栏位置设置居中在桌面边缘。</summary>
        DesktopExpanded,

        /// <summary>PPT 放映展开：贴放映窗口底部，使用放映档边距。</summary>
        PptExpanded,

        /// <summary>全屏（白板/黑板）展开：贴边但不进任务栏，当前与放映档共用边距。</summary>
        FullScreenExpanded
    }

    public partial class MainWindow
    {
        /// <summary>
        /// 浮动栏目标位置（主窗口客户区 DIP，Left/Top 为工具栏左上角，Right/Bottom 仅为占位）。
        /// 工具栏窗口为紧凑视口小窗，布局真值仍是主窗口坐标，窗口几何由它换算得出。
        /// </summary>
        internal static readonly DependencyProperty FloatingBarTargetMarginProperty =
            DependencyProperty.Register(
                nameof(FloatingBarTargetMargin),
                typeof(Thickness),
                typeof(MainWindow),
                new PropertyMetadata(new Thickness(0, 0, -2000, -200), OnFloatingBarTargetMarginChanged));

        internal Thickness FloatingBarTargetMargin
        {
            get => (Thickness)GetValue(FloatingBarTargetMarginProperty);
            set => SetValue(FloatingBarTargetMarginProperty, value);
        }

        private static void OnFloatingBarTargetMarginChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is MainWindow mw && !mw.IsFloatingBarWindowSpringRunning)
            {
                mw.ScheduleFloatingBarWindowGeometryUpdate();
            }
        }

        private bool _floatingBarGeometryUpdateQueued;
        private double _floatingBarWindowMaxLongExtent;
        private double _floatingBarWindowMaxThickness;
        private bool? _floatingBarWindowCacheIsVertical;
        private double _floatingBarWindowCacheScale = double.NaN;

        /// <summary>已经给窗口留出的长边预算（DIP，高水位）。</summary>
        private double _floatingBarBudgetedLongExtent;

        /// <summary>最近一次窗口提交的屏幕位置与主窗口原点（物理像素）。</summary>
        private bool _floatingBarCachedGeometryValid;
        private int _floatingBarCachedWindowX;
        private int _floatingBarCachedWindowY;
        private Point _floatingBarCachedOwnerOrigin;

        /// <summary>实测的工具栏几何（相对工具栏窗口）：长边尺寸、厚度、把手中心到长边起点的距离。</summary>
        private bool _floatingBarWindowMetricsValid;
        private double _floatingBarWindowMetricsExtent;
        private double _floatingBarWindowMetricsThickness;
        private double _floatingBarWindowMetricsHeadOffset;

        /// <summary>长边在“2 × 最大宽度”之外再留的余量（DIP），容纳 EaseOutBack 过冲。</summary>
        private const double FloatingBarWindowOvershootPadding = 64.0;

        /// <summary>短边上下/左右额外留白（DIP），容纳四边投影、把手 1.05x 轻按缩放与方形回弹，不被 HWND 裁剪。</summary>
        private const double FloatingBarWindowShortAxisPadding = 16.0;

        /// <summary>合并同一帧内的多次位置变化，只做一次窗口几何更新。</summary>
        internal void ScheduleFloatingBarWindowGeometryUpdate()
        {
            if (isDragDropInEffect || IsFloatingBarWindowSpringRunning) return;
            if (_floatingBarGeometryUpdateQueued) return;
            _floatingBarGeometryUpdateQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _floatingBarGeometryUpdateQueued = false;
                UpdateFloatingBarWindowGeometry();
            }), DispatcherPriority.Render);
        }

        /// <summary>
        /// 仅跟随主窗口平移 HWND，不改窗口尺寸也不改内容 Margin。
        /// 跨度动画 / 换边动画期间窗口尺寸与内容锚点保持冻结，杜绝 Win32/WPF 异线程错帧闪动。
        /// </summary>
        private void RepositionFloatingBarWindowOnly(FloatingToolbarWindow window)
        {
            Point origin;
            try { origin = PointToScreen(new Point(0, 0)); }
            catch { return; }

            int baseX, baseY;
            if (!window.TryGetBarWindowRectPx(out baseX, out baseY, out _, out _))
            {
                baseX = _floatingBarCachedWindowX;
                baseY = _floatingBarCachedWindowY;
            }

            int dx = (int)Math.Round(origin.X - _floatingBarCachedOwnerOrigin.X);
            int dy = (int)Math.Round(origin.Y - _floatingBarCachedOwnerOrigin.Y);
            int x = baseX + dx;
            int y = baseY + dy;

            if (dx != 0 || dy != 0)
            {
                window.SetBarWindowPosition(x, y);
            }

            _floatingBarCachedWindowX = x;
            _floatingBarCachedWindowY = y;
            _floatingBarCachedOwnerOrigin = origin;
            FloatingBarTraceSnapshot("geo-move-only");
        }

        /// <summary>
        /// 刚体弹簧专用：直接按当前视觉 Margin 平移 HWND，不动内容 Margin、不触发布局、不改尺寸。
        /// 保证垂直折叠/展开/居中吸附全程零裁剪、零重绘、零闪动。
        /// </summary>
        internal bool TryTranslateFloatingBarWindowForSpring(double visualMarginLeft, double visualMarginTop)
        {
            var window = _floatingToolbarWindow;
            var bar = ViewboxFloatingBar;
            if (window == null || bar == null || !window.IsLoaded || !IsLoaded) return false;
            if (!_floatingBarCachedGeometryValid) return false;

            if (!TryGetOwnerOriginAndDpi(out Point ownerOrigin, out double dpiX, out double dpiY))
                return false;

            double localLeft = bar.Margin.Left;
            double localTop = bar.Margin.Top;
            if (!double.IsFinite(localLeft) || !double.IsFinite(localTop)) return false;

            double windowLeft = visualMarginLeft - localLeft;
            double windowTop = visualMarginTop - localTop;
            int x = (int)Math.Round(ownerOrigin.X + windowLeft * dpiX);
            int y = (int)Math.Round(ownerOrigin.Y + windowTop * dpiY);

            window.SetBarWindowPosition(x, y);
            _floatingBarCachedWindowX = x;
            _floatingBarCachedWindowY = y;
            _floatingBarCachedOwnerOrigin = ownerOrigin;
            return true;
        }

        private bool TryGetOwnerOriginAndDpi(out Point ownerOrigin, out double dpiScaleX, out double dpiScaleY)
        {
            ownerOrigin = default;
            dpiScaleX = 1.0;
            dpiScaleY = 1.0;
            try
            {
                ownerOrigin = PointToScreen(new Point(0, 0));
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                    dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
                }
            }
            catch
            {
                return false;
            }

            if (!(dpiScaleX > 0)) dpiScaleX = 1.0;
            if (!(dpiScaleY > 0)) dpiScaleY = 1.0;
            return double.IsFinite(ownerOrigin.X) && double.IsFinite(ownerOrigin.Y);
        }

        private bool _floatingBarWindowGeometryMotionHooked;

        /// <summary>点击展开/收起时落位故意不夹屏幕（动画期间允许溢出），落定后若真越界再柔和拉回屏内。</summary>
        private bool _floatingBarConstrainWhenSettled;

        internal void HookFloatingBarWindowGeometryMotion()
        {
            if (_floatingBarWindowGeometryMotionHooked) return;
            _floatingBarWindowGeometryMotionHooked = true;
            ToolbarRegistry.ExtentSettled += () =>
            {
                if (ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching) return;

                if (_floatingBarConstrainWhenSettled && !isDragDropInEffect && !IsFloatingBarHeadFlipAnimating)
                {
                    _floatingBarConstrainWhenSettled = false;
                    ConstrainFloatingBarToScreenAfterSettle();
                }

                if (!IsFloatingBarWindowSpringRunning)
                {
                    ScheduleFloatingBarWindowGeometryUpdate();
                }
            };
        }

        /// <summary>
        /// 动画落定后的屏内约束：若整条工具栏本就在屏内，零写入零重排；
        /// 仅在贴边展开导致确实溢出屏幕时，平滑拉回屏内。
        /// </summary>
        private void ConstrainFloatingBarToScreenAfterSettle()
        {
            try
            {
                TryGetFloatingBarHeadScreenAxis(IsVerticalToolbar, out double headBeforePx);

                ViewboxFloatingBar.UpdateLayout();
                RefreshFloatingBarSizeCache(true);

                var margin = FloatingBarTargetMargin;
                double clampedAlong = IsVerticalToolbar
                    ? PlaceFloatingBarFromHead(GetCurrentFloatingBarHeadTop(), _cachedFloatingBarHeight,
                        _cachedFloatingBarHeadHeight, _cachedScreenHeight, constrain: true, allowFlip: false)
                    : PlaceFloatingBarFromHead(GetCurrentFloatingBarHeadLeft(), _cachedFloatingBarWidth,
                        _cachedFloatingBarHeadWidth, _cachedScreenWidth, constrain: true, allowFlip: false);

                double currentAlong = IsVerticalToolbar ? margin.Top : margin.Left;
                if (!double.IsFinite(clampedAlong) || Math.Abs(clampedAlong - currentAlong) <= 0.5)
                {
                    // 已在屏内：不改 Margin、不搬窗口
                    return;
                }

                var target = IsVerticalToolbar
                    ? new Thickness(margin.Left, clampedAlong, -2000, -200)
                    : new Thickness(clampedAlong, margin.Top, -2000, -200);

                if (IsFloatingBarMotionEnabled)
                {
                    _ = MoveFloatingBarTo(target, animate: true);
                }
                else
                {
                    FloatingBarTargetMargin = target;
                    SaveFloatingBarHeadPosition(new Point(GetCurrentFloatingBarHeadLeft(), GetCurrentFloatingBarHeadTop()));
                    SyncFloatingBarCenterFollowBaseline();
                    UpdateFloatingBarWindowGeometry(force: true);
                }

                if (TryGetFloatingBarHeadScreenAxis(IsVerticalToolbar, out double headAfterPx) &&
                    double.IsFinite(headBeforePx) && double.IsFinite(headAfterPx))
                {
                    FloatingBarTrace(
                        $"settle-constrain-headΔ Δ={headAfterPx - headBeforePx:F1} "
                        + $"before={headBeforePx:F1} after={headAfterPx:F1} " + FloatingBarGeoSnapshot());
                }
                FloatingBarTraceSnapshot("settle-constrain");
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"[FloatingBar] 动画落定后夹回屏幕失败: {ex.Message}");
            }
        }

        private bool TryGetFloatingBarArrangedHeadOffset(out double headOffset)
        {
            headOffset = 0;
            var window = _floatingToolbarWindow;
            var bar = ViewboxFloatingBar;
            if (window == null || bar == null || !window.IsLoaded || !IsLoaded) return false;
            return TryMeasureFloatingBarMetrics(window, bar, IsVerticalToolbar, out _, out _, out headOffset);
        }

        private bool TryGetFloatingBarRenderedHeadOffset(out double headLeftOffset, out double headHalfExtent)
        {
            headLeftOffset = 0;
            headHalfExtent = 0;

            var bar = ViewboxFloatingBar;
            var drag = FindDragHandleInRoot();
            if (bar == null || drag == null) return false;
            if (!(drag.ActualWidth > 0.5) || !(drag.ActualHeight > 0.5)) return false;

            try
            {
                bool vertical = IsVerticalToolbar;
                var toBar = drag.TransformToAncestor(bar);
                Point center = toBar.Transform(new Point(drag.ActualWidth / 2.0, drag.ActualHeight / 2.0));
                double centerAxis = vertical ? center.Y : center.X;
                if (!double.IsFinite(centerAxis)) return false;

                headHalfExtent = vertical ? drag.ActualHeight / 2.0 : drag.ActualWidth / 2.0;
                headLeftOffset = centerAxis - headHalfExtent;
                return double.IsFinite(headLeftOffset);
            }
            catch
            {
                return false;
            }
        }

        /// <summary>主窗口 DPI 缩放。</summary>
        private double GetFloatingBarDpiScale(bool vertical)
        {
            double dpi = 1;
            try
            {
                var source = PresentationSource.FromVisual(this);
                if (source?.CompositionTarget != null)
                {
                    dpi = vertical
                        ? source.CompositionTarget.TransformToDevice.M22
                        : source.CompositionTarget.TransformToDevice.M11;
                }
            }
            catch
            {
                dpi = 1;
            }

            return dpi > 0 ? dpi : 1;
        }

        /// <summary>工具栏尺寸/朝向/缩放/换边变化后作废实测几何，重新量取。</summary>
        internal void InvalidateFloatingBarWindowMetrics()
        {
            _floatingBarWindowMetricsValid = false;
            if (!ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching
                && !isDragDropInEffect && !IsFloatingBarWindowSpringRunning)
            {
                ScheduleFloatingBarWindowGeometryUpdate();
            }
        }

        /// <summary>工具栏方向/缩放/布局重建后重置窗口尺寸高水位缓存。</summary>
        internal void ResetFloatingBarWindowSizeCache()
        {
            _floatingBarWindowMaxLongExtent = 0;
            _floatingBarWindowMaxThickness = 0;
            _floatingBarBudgetedLongExtent = 0;
            _floatingBarWindowCacheIsVertical = null;
            _floatingBarWindowCacheScale = double.NaN;
            _floatingBarCachedGeometryValid = false;
            _floatingBarWindowMetricsValid = false;
            ScheduleFloatingBarWindowGeometryUpdate();
        }

        /// <summary>量取工具栏与把手的实际几何（窗口 DIP）。</summary>
        private bool TryMeasureFloatingBarMetrics(FloatingToolbarWindow window, Viewbox bar, bool vertical,
            out double extent, out double thickness, out double headOffset)
        {
            extent = _floatingBarWindowMetricsExtent;
            thickness = _floatingBarWindowMetricsThickness;
            headOffset = _floatingBarWindowMetricsHeadOffset;
            if (_floatingBarWindowMetricsValid &&
                !(ToolbarRegistry.IsExtentAnimating && FloatingBarHeadAtEnd))
            {
                return true;
            }

            var drag = FindDragHandleInRoot();
            if (drag == null) return false;

            try
            {
                bar.UpdateLayout();
                if (drag.ActualWidth < 0.5 || drag.ActualHeight < 0.5) return false;

                var headSlot = LayoutInformation.GetLayoutSlot(drag);
                double headCenter = GetLayoutOffsetAlongAxis(drag, bar, vertical)
                    + (vertical ? headSlot.Height : headSlot.Width) / 2.0;

                double scaleX = GetFloatingBarScaleX();
                double scaleY = GetFloatingBarScaleY();
                double scaleLong = vertical ? scaleY : scaleX;
                double scaleShort = vertical ? scaleX : scaleY;

                double rawExtent = vertical ? bar.ActualHeight : bar.ActualWidth;
                double rawThickness = vertical ? bar.ActualWidth : bar.ActualHeight;
                if (!(rawExtent > 0.5) || !(rawThickness > 0.5)) return false;

                // bar.ActualWidth/Height 与 LayoutSlot 均为 LayoutTransform 之前的未缩放局部坐标，
                // 必须乘以当前缩放倍率，否则 scale < 1（紧凑/缩放模式）会得到虚大的未缩放尺寸。
                double measuredExtent = rawExtent * scaleLong;
                double measuredThickness = rawThickness * scaleShort;
                headCenter *= scaleLong;

                if (!(measuredExtent > 0) || !(measuredThickness > 0) || !double.IsFinite(headCenter)) return false;

                headCenter = Math.Min(measuredExtent, Math.Max(0, headCenter));

                _floatingBarWindowMetricsExtent = measuredExtent;
                _floatingBarWindowMetricsThickness = measuredThickness;
                _floatingBarWindowMetricsHeadOffset = headCenter;
                _floatingBarWindowMetricsValid = true;

                extent = measuredExtent;
                thickness = measuredThickness;
                headOffset = headCenter;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static double GetLayoutOffsetAlongAxis(FrameworkElement element, DependencyObject stopAncestor,
            bool vertical)
        {
            double offset = 0;
            DependencyObject current = element;
            while (current != null && !ReferenceEquals(current, stopAncestor))
            {
                if (current is FrameworkElement fe)
                {
                    var slot = LayoutInformation.GetLayoutSlot(fe);
                    offset += vertical ? slot.Y : slot.X;
                }
                current = VisualTreeHelper.GetParent(current);
            }
            return offset;
        }

        /// <summary>
        /// 借鉴 Inkeys <c>BarWindowViewportController</c> 的视口几何更新：
        /// - 首显即用 <see cref="ToolbarRegistry.MaximumPossibleExtent"/> 一次性预留 2×全展开宽度 + 过冲余量；
        /// - 短边上下/左右额外留 <see cref="FloatingBarWindowShortAxisPadding"/>，不裁投影与按压缩放；
        /// - <see cref="ViewboxFloatingBar"/> 永远固定 Left/Top 对齐，杜绝切换 Right/Center 引起的像素抖动与锚点跳闪；
        /// - 动画进行中绝不搬动或缩放 HWND（仅在主窗口移动时做纯平移跟随）；
        /// - 静止态优先命中 <c>keepWindow</c>，零 Win32 调用，只更新窗口内局部偏移。
        /// </summary>
        internal void UpdateFloatingBarWindowGeometry(bool force = false, bool forceRecenter = false)
        {
            var window = _floatingToolbarWindow;
            var bar = ViewboxFloatingBar;
            if (window == null || bar == null || !window.IsLoaded || !IsLoaded) return;

            if ((isDragDropInEffect || IsFloatingBarWindowSpringRunning) && !force) return;

            window.SetDebugOverlayEnabled(Settings.Advanced.IsFloatingBarWindowDebugOverlayEnabled);

            bool vertical = IsVerticalToolbar;

            // 动画（跨度变化 / 换边关键帧）进行中：窗口尺寸在启动前已一次性预留够，
            // 整段动画彻底冻结 HWND 尺寸与位置（仅跟随主窗口移动），杜绝异步跳闪。
            if (!force && (ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching) && _floatingBarCachedGeometryValid)
            {
                RepositionFloatingBarWindowOnly(window);
                return;
            }

            if (!TryMeasureFloatingBarMetrics(window, bar, vertical,
                out double extent, out double thickness, out double headOffset))
            {
                double fallbackWidth = Math.Max(1, GetFloatingBarScaledWidth());
                double fallbackHeight = Math.Max(1, GetFloatingBarScaledHeight());
                extent = vertical ? fallbackHeight : fallbackWidth;
                thickness = vertical ? fallbackWidth : fallbackHeight;

                double headExtent = vertical
                    ? GetFloatingBarHeadScaledHeight()
                    : GetFloatingBarHeadScaledWidth();
                headOffset = FloatingBarHeadAtEnd
                    ? Math.Max(0, extent - headExtent / 2.0)
                    : Math.Min(extent, headExtent / 2.0);
            }

            double scaleLong = vertical ? GetFloatingBarScaleY() : GetFloatingBarScaleX();
            double scaleShort = vertical ? GetFloatingBarScaleX() : GetFloatingBarScaleY();

            // 朝向（横⇄竖）或整体缩放发生变化时自动清零旧高水位缓存，
            // 防止上一朝向的长边污染当前朝向的短边厚度（如 416px 高度串到横栏）。
            if (_floatingBarWindowCacheIsVertical != vertical ||
                !double.IsFinite(_floatingBarWindowCacheScale) ||
                Math.Abs(_floatingBarWindowCacheScale - scaleLong) > 0.01)
            {
                _floatingBarWindowMaxLongExtent = 0;
                _floatingBarWindowMaxThickness = 0;
                _floatingBarBudgetedLongExtent = 0;
                _floatingBarWindowCacheIsVertical = vertical;
                _floatingBarWindowCacheScale = scaleLong;
            }

            double preReservedLong = ToolbarRegistry.MaximumPossibleExtent * scaleLong;

            double longExtentBudget = Math.Max(extent, preReservedLong);
            if (ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching)
            {
                longExtentBudget = Math.Max(longExtentBudget, extent + ToolbarRegistry.PredictedExpansionExtentDelta(vertical));
            }

            _floatingBarWindowMaxLongExtent = Math.Max(_floatingBarWindowMaxLongExtent, longExtentBudget);
            _floatingBarWindowMaxThickness = Math.Max(_floatingBarWindowMaxThickness, Math.Max(58.0 * scaleShort, thickness));
            _floatingBarBudgetedLongExtent = _floatingBarWindowMaxLongExtent;

            // 预留 2.5 × 最大跨度 + 过冲余量（把手居中位于 1.25 × maxExtent 处）：
            // 即使居中态从鼠标切到批注把把手向左/上平移 ~0.35 × maxExtent，
            // 两侧依然各剩 >= 0.9 × maxExtent（覆盖完整展开态），随后拖到任意边缘触发换边
            // 100% 命中 keepWindow，全程零裁剪、零 HWND 搬动/缩放闪动。
            double windowLongSide = Math.Max(extent, _floatingBarWindowMaxLongExtent) * 2.5
                + FloatingBarWindowOvershootPadding;
            double windowShortSide = _floatingBarWindowMaxThickness + FloatingBarWindowShortAxisPadding * 2.0;

            double windowWidth = vertical ? windowShortSide : windowLongSide;
            double windowHeight = vertical ? windowLongSide : windowShortSide;

            if (!double.IsFinite(windowWidth) || windowWidth < 1) windowWidth = Math.Max(1, thickness + FloatingBarWindowShortAxisPadding * 2.0);
            if (!double.IsFinite(windowHeight) || windowHeight < 1) windowHeight = Math.Max(1, thickness + FloatingBarWindowShortAxisPadding * 2.0);

            var margin = FloatingBarTargetMargin;
            if (!TryGetOwnerOriginAndDpi(out Point ownerOrigin, out double dpiScaleX, out double dpiScaleY))
                return;

            window.TryGetBarWindowRectPx(out int curX, out int curY, out int curW, out int curH);

            // keepWindow 检查的是当前真实跨度（以及进行中的非换边扩张增量），
            // 不能把预留最大宽度无条件加到 margin 右侧——否则换边中点/左向展开时会误判右侧越界而搬动 HWND。
            double activeExpansion = ToolbarRegistry.IsExtentAnimating && !ToolbarRegistry.IsSideSwitching
                ? ToolbarRegistry.PredictedExpansionExtentDelta(vertical)
                : 0.0;
            double containedExtent = extent + activeExpansion;
            double longStart = vertical ? margin.Top : margin.Left;

            double barPxX = ownerOrigin.X + (vertical ? (margin.Left - FloatingBarWindowShortAxisPadding) : longStart) * dpiScaleX;
            double barPxY = ownerOrigin.Y + (vertical ? longStart : (margin.Top - FloatingBarWindowShortAxisPadding)) * dpiScaleY;
            double barPxW = Math.Max(1.0, (vertical ? (thickness + FloatingBarWindowShortAxisPadding * 2.0) : containedExtent) * dpiScaleX);
            double barPxH = Math.Max(1.0, (vertical ? containedExtent : (thickness + FloatingBarWindowShortAxisPadding * 2.0)) * dpiScaleY);

            // 允许 ±1.5px 的 DPI 取整容差，防止因 125%/150%/250% 缩放小数像素误判重摆窗口
            const double pxTol = 1.5;
            bool windowOnScreen = curW > 0 && curH > 0 && curX > -5000 && curY > -5000;
            bool keepWindow = !forceRecenter
                && windowOnScreen
                && curW + pxTol >= windowWidth * dpiScaleX
                && curH + pxTol >= windowHeight * dpiScaleY
                && barPxX >= curX - pxTol
                && barPxY >= curY - pxTol
                && barPxX + barPxW <= curX + curW + pxTol
                && barPxY + barPxH <= curY + curH + pxTol;

            double localLeft, localTop, windowLeft, windowTop;
            bool needsWindowResize = false;

            if (keepWindow)
            {
                windowLeft = (curX - ownerOrigin.X) / dpiScaleX;
                windowTop = (curY - ownerOrigin.Y) / dpiScaleY;
                localLeft = margin.Left - windowLeft;
                localTop = margin.Top - windowTop;
                if (!double.IsFinite(localLeft)) localLeft = 0;
                if (!double.IsFinite(localTop)) localTop = 0;

                FloatingBarTrace(
                    $"geo-keep extent={extent:F1} local=({localLeft:F1},{localTop:F1}) "
                    + $"winLeftTop=({windowLeft:F1},{windowTop:F1}) "
                    + $"barPx=({barPxX:F0},{barPxY:F0} {barPxW:F0}x{barPxH:F0}) winPx=({curX},{curY} {curW}x{curH})");
            }
            else
            {
                window.SetBarContentSize(windowWidth, windowHeight);
                needsWindowResize = true;

                // 仅在动画进行中才允许原地扩容（避免打断当前帧）；
                // 静止态（包括首显从初始小窗扩容到 2×全展开宽）必须重新把把手居中到窗口正中，
                // 确保左右两侧都留足展开余量，后续模式切换与换边 100% 命中 keepWindow。
                bool canGrowInPlace = windowOnScreen
                    && (ToolbarRegistry.IsExtentAnimating || ToolbarRegistry.IsSideSwitching)
                    && barPxX >= curX - pxTol
                    && barPxY >= curY - pxTol
                    && barPxX + barPxW <= curX + windowWidth * dpiScaleX + pxTol
                    && barPxY + barPxH <= curY + windowHeight * dpiScaleY + pxTol;

                if (canGrowInPlace)
                {
                    windowLeft = (curX - ownerOrigin.X) / dpiScaleX;
                    windowTop = (curY - ownerOrigin.Y) / dpiScaleY;
                    localLeft = margin.Left - windowLeft;
                    localTop = margin.Top - windowTop;
                }
                else
                {
                    if (vertical)
                    {
                        localTop = LocalAnchor(windowHeight, headOffset);
                        localLeft = FloatingBarWindowShortAxisPadding;
                    }
                    else
                    {
                        localLeft = LocalAnchor(windowWidth, headOffset);
                        localTop = FloatingBarWindowShortAxisPadding;
                    }

                    windowLeft = margin.Left - localLeft;
                    windowTop = margin.Top - localTop;
                }

                if (!double.IsFinite(localLeft)) localLeft = 0;
                if (!double.IsFinite(localTop)) localTop = 0;
            }

            // 永远固定 Left / Top 对齐：消除 HorizontalAlignment.Right/Center 切换闪动与 UseLayoutRounding 抖动。
            bar.BeginAnimation(FrameworkElement.MarginProperty, null);
            if (bar.HorizontalAlignment != HorizontalAlignment.Left)
                bar.HorizontalAlignment = HorizontalAlignment.Left;
            if (bar.VerticalAlignment != VerticalAlignment.Top)
                bar.VerticalAlignment = VerticalAlignment.Top;

            var nextLocalMargin = new Thickness(localLeft, localTop, -2000, -200);
            bool marginChanged = Math.Abs(bar.Margin.Left - nextLocalMargin.Left) > 0.01
                || Math.Abs(bar.Margin.Top - nextLocalMargin.Top) > 0.01
                || Math.Abs(bar.Margin.Right - nextLocalMargin.Right) > 0.01
                || Math.Abs(bar.Margin.Bottom - nextLocalMargin.Bottom) > 0.01;
            if (marginChanged)
            {
                bar.Margin = nextLocalMargin;
            }

            if (marginChanged || needsWindowResize)
            {
                bar.UpdateLayout();
            }

            if (needsWindowResize)
            {
                bool resized = window.SetBarWindowSize(windowWidth, windowHeight);
                if (resized)
                {
                    FloatingBarTrace(
                        $"geo-window-size keep={keepWindow} beforePx=({curW},{curH}) "
                        + $"afterDip=({windowWidth:F1},{windowHeight:F1}) " + FloatingBarGeoSnapshot());
                }
            }

            bool debugOverlay = Settings?.Advanced?.IsFloatingBarWindowDebugOverlayEnabled == true;
            if (debugOverlay)
            {
                double anchorX = vertical ? localLeft + thickness / 2.0 : localLeft + headOffset;
                double anchorY = vertical ? localTop + headOffset : localTop + thickness / 2.0;
                window.SetDebugAnchor(anchorX, anchorY);
            }

            int x = (int)Math.Round(ownerOrigin.X + windowLeft * dpiScaleX);
            int y = (int)Math.Round(ownerOrigin.Y + windowTop * dpiScaleY);
            if (keepWindow)
            {
                x = curX;
                y = curY;
            }
            else if (x != curX || y != curY)
            {
                FloatingBarTrace(
                    $"geo-window-move keep=False beforePx=({curX},{curY}) afterPx=({x},{y}) "
                    + FloatingBarGeoSnapshot());
                window.SetBarWindowPosition(x, y);
            }

            _floatingBarCachedWindowX = x;
            _floatingBarCachedWindowY = y;
            _floatingBarCachedOwnerOrigin = ownerOrigin;
            _floatingBarCachedGeometryValid = true;

            FloatingBarTrace(
                $"geo force={force} keep={keepWindow} vertical={vertical} extent={extent:F1} thickness={thickness:F1} "
                + $"headOffset={headOffset:F1} local=({localLeft:F1},{localTop:F1}) "
                + $"winLeftTop=({windowLeft:F1},{windowTop:F1}) budget={_floatingBarBudgetedLongExtent:F1} "
                + FloatingBarGeoSnapshot());
        }

        /// <summary>
        /// 启动换边关键帧前确保当前 HWND 同时容纳换边前与换边后的整条工具栏，
        /// 避免因历史居中偏移或插件增宽导致换边后半程被 HWND 裁切并在落定帧搬窗闪动。
        /// 正常情况下 3× 预算已直接覆盖，零 Win32 调用。
        /// </summary>
        internal void EnsureFloatingBarWindowCoversFlipSpan(
            double head, double extent, double headExtent, bool nextHeadAtEnd)
        {
            var window = _floatingToolbarWindow;
            var bar = ViewboxFloatingBar;
            if (window == null || bar == null || !window.IsLoaded || !IsLoaded) return;
            if (!TryGetOwnerOriginAndDpi(out Point ownerOrigin, out double dpiX, out double dpiY)) return;
            if (!window.TryGetBarWindowRectPx(out int curX, out int curY, out int curW, out int curH)) return;

            bool vertical = IsVerticalToolbar;
            double dpi = vertical ? dpiY : dpiX;
            double originAxis = vertical ? ownerOrigin.Y : ownerOrigin.X;
            double winStart = vertical ? curY : curX;
            double winEnd = winStart + (vertical ? curH : curW);

            double curBarStart = FloatingBarHeadAtEnd ? (head - Math.Max(0, extent - headExtent)) : head;
            double nextBarStart = nextHeadAtEnd ? (head - Math.Max(0, extent - headExtent)) : head;
            double minDip = Math.Min(curBarStart, nextBarStart) - FloatingBarWindowOvershootPadding * 0.5;
            double maxDip = Math.Max(curBarStart + extent, nextBarStart + extent) + FloatingBarWindowOvershootPadding * 0.5;

            double minPx = originAxis + minDip * dpi;
            double maxPx = originAxis + maxDip * dpi;
            if (minPx >= winStart - 1.5 && maxPx <= winEnd + 1.5)
            {
                return;
            }

            // 罕见兜底：动画启动前一次性把把手重新居中进足够宽的窗口（之后 400ms 动画期彻底冻结 HWND）。
            _floatingBarWindowMaxLongExtent = Math.Max(_floatingBarWindowMaxLongExtent, extent);
            _floatingBarWindowMetricsValid = false;
            UpdateFloatingBarWindowGeometry(force: true, forceRecenter: true);
        }

        /// <summary>窗口内长边锚点：把把手中心放在窗口正中。</summary>
        private static double LocalAnchor(double clientExtent, double headOffset)
            => clientExtent / 2.0 - headOffset;

        private bool IsPptPlacementScene =>
            PptLifecyclePhase == PptPresentationPhase.Starting ||
            (IsInPPTPresentationMode &&
             PptLifecyclePhase != PptPresentationPhase.Ending);

        internal FloatingBarPlacement CurrentFloatingBarPlacement
        {
            get
            {
                if (isFloatingBarFolded) return FloatingBarPlacement.Folded;
                return IsPptPlacementScene
                    ? FloatingBarPlacement.PptExpanded
                    : FloatingBarPlacement.DesktopExpanded;
            }
        }

        internal bool PostToUiThread(Action action, string context = null)
        {
            if (action == null) return false;

            var dispatcher = Dispatcher;
            if (dispatcher == null || dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
                return false;

            if (dispatcher.CheckAccess())
            {
                action();
                return true;
            }

            if (!string.IsNullOrEmpty(context))
            {
                LogHelper.WriteLogToFile($"[Toolbar] {context} 不在 UI 线程，已封送", LogHelper.LogType.Trace);
            }

            _ = dispatcher.BeginInvoke(DispatcherPriority.Normal, action);
            return true;
        }

        internal void ShowFloatingBar(FloatingBarPlacement placement, bool skipAnimation = false)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUiThread(() => ShowFloatingBar(placement, skipAnimation), "浮动栏落位");
                return;
            }

            if (placement == FloatingBarPlacement.Folded)
            {
                RestoreFoldedAppearance();
                return;
            }

            if (isFloatingBarFolded) return;

            switch (placement)
            {
                case FloatingBarPlacement.PptExpanded:
                case FloatingBarPlacement.FullScreenExpanded:
                    ViewboxFloatingBarMarginAnimation(FloatingBarEdgeExpandedPpt, false, skipAnimation);
                    break;
                default:
                    ViewboxFloatingBarMarginAnimation(FloatingBarEdgeExpandedDesktop, true, skipAnimation);
                    break;
            }
        }

        internal bool ApplyFloatingBarPlacementForCurrentMode(bool skipAnimation = false)
        {
            if (ReapplyFoldPositionIfFolded()) return true;
            ShowFloatingBar(CurrentFloatingBarPlacement, skipAnimation);
            return false;
        }

        internal void ResetFloatingBarToDefaultPlacement(FloatingBarPlacement placement)
        {
            if (!Dispatcher.CheckAccess())
            {
                PostToUiThread(() => ResetFloatingBarToDefaultPlacement(placement), "重置浮动栏位置");
                return;
            }

            if (isFloatingBarFolded)
            {
                RestoreFoldedAppearance();
                return;
            }

            _userHasDraggedFloatingBar = false;
            pointDesktop = new Point(-1, -1);
            pointPPT = new Point(-1, -1);
            _floatingBarCenteredMode = true;
            _floatingBarRestoreCenteredAfterExpand = false;

            if (placement == FloatingBarPlacement.PptExpanded)
                PureViewboxFloatingBarMarginAnimationInPPTMode();
            else
                PureViewboxFloatingBarMarginAnimationInDesktopMode();
        }
    }
}
