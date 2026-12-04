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
        /// 工具栏窗口改成小窗后，布局真实值仍是主窗口坐标，窗口几何由它换算得出。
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
            (d as MainWindow)?.ScheduleFloatingBarWindowGeometryUpdate();
        }

        private bool _floatingBarGeometryUpdateQueued;
        private double _floatingBarWindowMaxLongExtent;
        private double _floatingBarWindowMaxThickness;

        /// <summary>
        /// 实测的工具栏几何（相对工具栏窗口）：长边尺寸、厚度、把手中心到长边起点的距离。
        /// 用实测值而不是"宽度 - 把手宽"的公式，换边/展开后把手始终落在窗口正中。
        /// </summary>
        private bool _floatingBarWindowMetricsValid;
        private double _floatingBarWindowMetricsExtent;
        private double _floatingBarWindowMetricsThickness;
        private double _floatingBarWindowMetricsHeadOffset;

        /// <summary>
        /// 长边在"最大宽度"之外再留的余量（DIP）：给弹簧过冲和居中跟随的临时位移用，
        /// 避免动画瞬间被窗口边界裁掉。
        /// </summary>
        private const double FloatingBarWindowOvershootPadding = 64.0;

        /// <summary>合并同一帧内的多次位置变化，只做一次窗口几何更新。</summary>
        internal void ScheduleFloatingBarWindowGeometryUpdate()
        {
            if (_floatingBarGeometryUpdateQueued) return;
            _floatingBarGeometryUpdateQueued = true;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _floatingBarGeometryUpdateQueued = false;
                UpdateFloatingBarWindowGeometry();
            }), DispatcherPriority.Render);
        }

        /// <summary>工具栏尺寸/朝向/缩放/换边变化后作废实测几何，重新量取。</summary>
        internal void InvalidateFloatingBarWindowMetrics()
        {
            _floatingBarWindowMetricsValid = false;
            ScheduleFloatingBarWindowGeometryUpdate();
        }

        /// <summary>工具栏方向/缩放变化后允许窗口重新量取尺寸（高水位缓存作废）。</summary>
        internal void ResetFloatingBarWindowSizeCache()
        {
            _floatingBarWindowMaxLongExtent = 0;
            _floatingBarWindowMaxThickness = 0;
            _floatingBarWindowMetricsValid = false;
            ScheduleFloatingBarWindowGeometryUpdate();
        }

        /// <summary>量取工具栏与把手的实际几何（窗口 DIP）。失败时调用方退回估算值。</summary>
        private bool TryMeasureFloatingBarMetrics(FloatingToolbarWindow window, Viewbox bar, bool vertical,
            out double extent, out double thickness, out double headOffset)
        {
            extent = _floatingBarWindowMetricsExtent;
            thickness = _floatingBarWindowMetricsThickness;
            headOffset = _floatingBarWindowMetricsHeadOffset;
            if (_floatingBarWindowMetricsValid) return true;

            var drag = FindDragHandleInRoot();
            if (drag == null) return false;

            try
            {
                bar.UpdateLayout();
                if (drag.ActualWidth < 0.5 || drag.ActualHeight < 0.5) return false;

                // 用**布局槽**累加把手在工具栏内的位置，而不是 TransformToAncestor：
                // 弹簧/居中跟随/分段动画会改 RenderTransform，换算出来的坐标会把
                // 动画中途的视觉偏移当成真实位置，动画结束后又不会再触发重算，
                // 结果锚点被永久带偏（展开后整条栏偏右就是这么来的）。
                var headSlot = LayoutInformation.GetLayoutSlot(drag);
                double headCenter = GetLayoutOffsetAlongAxis(drag, bar, vertical)
                    + (vertical ? headSlot.Height : headSlot.Width) / 2.0;

                double measuredExtent = vertical ? bar.ActualHeight : bar.ActualWidth;
                double measuredThickness = vertical ? bar.ActualWidth : bar.ActualHeight;

                // 布局还没跑完时 ActualWidth/Height 是 0：拿它做比例换算会除零得到 ±Infinity，
                // 一路传到 bar.Margin 会抛 ArgumentException（"-Infinity,... 不是 Margin 的有效值"）。
                if (!(measuredExtent > 0.5) || !(measuredThickness > 0.5)) return false;

                // LayoutTransform 不计入 ActualWidth/布局槽：按缩放后的估算值兜底取大。
                double estimatedExtent = vertical ? GetFloatingBarScaledHeight() : GetFloatingBarScaledWidth();
                double estimatedThickness = vertical ? GetFloatingBarScaledWidth() : GetFloatingBarScaledHeight();
                if (estimatedExtent > measuredExtent + 0.5)
                {
                    double ratio = estimatedExtent / measuredExtent;
                    if (double.IsFinite(ratio)) headCenter *= ratio;
                }

                measuredExtent = Math.Max(measuredExtent, estimatedExtent);
                measuredThickness = Math.Max(measuredThickness, estimatedThickness);
                if (!(measuredExtent > 0) || !(measuredThickness > 0)) return false;
                if (!double.IsFinite(headCenter)) return false;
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

        /// <summary>沿长边方向累加布局槽原点，得到元素相对工具栏布局原点的偏移（不含 RenderTransform）。</summary>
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
        /// 依据目标 Margin 和工具栏实际几何，摆放工具栏小窗：
        /// - 长边固定为 2 × 工具栏历史最大长边 + <see cref="FloatingBarWindowOvershootPadding"/>，
        ///   窗口尺寸不再随每次展开/收回来回变，过冲动画也有余量；
        /// - 短边 = 工具栏厚度；
        /// - 拖动把手（实测位置）固定在小窗长边正中：窗口位置永远等于「把手屏幕坐标 - 半个窗口」，
        ///   单一锚点、不做居中兜底，避免为对齐再挪一次窗口导致闪动。
        ///   窗口本身可以比屏幕/WPF 布局槽更宽——内容根是 Canvas，不裁剪子元素。
        /// </summary>
        internal void UpdateFloatingBarWindowGeometry()
        {
            var window = _floatingToolbarWindow;
            var bar = ViewboxFloatingBar;
            if (window == null || bar == null || !window.IsLoaded || !IsLoaded) return;

            // 设置文件可能晚于窗口创建才加载，几何更新时顺便同步一次调试描边。
            window.SetDebugOverlayEnabled(Settings.Advanced.IsFloatingBarWindowDebugOverlayEnabled);

            bool vertical = IsVerticalToolbar;

            if (!TryMeasureFloatingBarMetrics(window, bar, vertical,
                out double extent, out double thickness, out double headOffset))
            {
                // 兜底：量不到把手时退回旧公式，窗口仍跟随目标位置。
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

            _floatingBarWindowMaxLongExtent = Math.Max(_floatingBarWindowMaxLongExtent, extent);
            _floatingBarWindowMaxThickness = Math.Max(_floatingBarWindowMaxThickness, thickness);

            // 长边按历史最大宽度固定，再加一点过冲余量；窗口不会随每次展开/收起来回改尺寸。
            double windowLongSide = Math.Max(extent, _floatingBarWindowMaxLongExtent) * 2.0
                + FloatingBarWindowOvershootPadding;
            double windowWidth = vertical ? _floatingBarWindowMaxThickness : windowLongSide;
            double windowHeight = vertical ? windowLongSide : _floatingBarWindowMaxThickness;

            // 任何一步量出非有限值都退回最小可用尺寸，绝不让 NaN/Infinity 流到窗口与 Margin 上。
            if (!double.IsFinite(windowWidth) || windowWidth < 1) windowWidth = Math.Max(1, thickness);
            if (!double.IsFinite(windowHeight) || windowHeight < 1) windowHeight = Math.Max(1, thickness);

            var margin = FloatingBarTargetMargin;

            // 申请窗口尺寸 + 显式内容尺寸。WPF Window 的 ActualWidth 仍会封顶在约 1550 DIP，
            // 但 HWND 表面（WM_GETMINMAXINFO 已放开）配合 Canvas 内容根可以正常渲染更宽的内容。
            window.SetBarWindowSize(windowWidth, windowHeight);
            window.SetBarContentSize(windowWidth, windowHeight);

            // 把手固定在窗口长边正中；2 倍宽 + 过冲余量保证整条工具栏始终落在窗口内。
            double localLeft, localTop, windowLeft, windowTop;
            if (vertical)
            {
                localTop = LocalAnchor(windowHeight, headOffset);
                localLeft = Math.Max(0, (windowWidth - thickness) / 2.0);
                windowLeft = margin.Left - localLeft;
                windowTop = margin.Top - localTop;
            }
            else
            {
                localLeft = LocalAnchor(windowWidth, headOffset);
                localTop = Math.Max(0, (windowHeight - thickness) / 2.0);
                windowLeft = margin.Left - localLeft;
                windowTop = margin.Top - localTop;
            }

            if (!double.IsFinite(localLeft)) localLeft = 0;
            if (!double.IsFinite(localTop)) localTop = 0;

            bar.BeginAnimation(FrameworkElement.MarginProperty, null);
            bar.Margin = new Thickness(localLeft, localTop, -2000, -200);

            bool debugOverlay = Settings?.Advanced?.IsFloatingBarWindowDebugOverlayEnabled == true;
            if (debugOverlay)
            {
                // 圆点标在「锚点」上：正常情况下它应当正好压在拖动图标中心。
                // 窗口被上限截短时把手不再位于窗口正中，圆点若画在窗口中心反而会误导。
                double anchorX = vertical ? localLeft + thickness / 2.0 : localLeft + headOffset;
                double anchorY = vertical ? localTop + headOffset : localTop + thickness / 2.0;
                window.SetDebugAnchor(anchorX, anchorY);

                LogHelper.WriteLogToFile(
                    $"[BarGeo] target=({margin.Left:F1},{margin.Top:F1}) vertical={vertical} "
                    + $"headAtEnd={FloatingBarHeadAtEnd} extent={extent:F1} thickness={thickness:F1} "
                    + $"headOffset={headOffset:F1} local=({localLeft:F1},{localTop:F1}) "
                    + $"winSize=({windowWidth:F1},{windowHeight:F1}) win=({windowLeft:F1},{windowTop:F1}) "
                    + $"scale=({GetFloatingBarScaleX():F2},{GetFloatingBarScaleY():F2})",
                    LogHelper.LogType.Trace);
            }

            Point ownerOrigin;
            try { ownerOrigin = PointToScreen(new Point(0, 0)); }
            catch { return; }

            double dpiScaleX = 1, dpiScaleY = 1;
            var source = PresentationSource.FromVisual(this);
            if (source?.CompositionTarget != null)
            {
                dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            int x = (int)Math.Round(ownerOrigin.X + windowLeft * dpiScaleX);
            int y = (int)Math.Round(ownerOrigin.Y + windowTop * dpiScaleY);
            window.SetBarWindowPosition(x, y);

            if (debugOverlay)
            {
                try
                {
                    bar.UpdateLayout();
                    var drag = FindDragHandleInRoot();
                    if (drag != null)
                    {
                        // 同样用布局槽校验（不含弹簧 RenderTransform）。
                        var headSlot = LayoutInformation.GetLayoutSlot(drag);
                        double headLocal = GetLayoutOffsetAlongAxis(drag, bar, vertical)
                            + (vertical ? headSlot.Height : headSlot.Width) / 2.0;
                        double anchor = (vertical ? localTop : localLeft) + headLocal;

                        LogHelper.WriteLogToFile(
                            $"[BarGeo] verify headLocal={headLocal:F1} anchor={anchor:F1} "
                            + $"winCenter={(vertical ? windowHeight / 2.0 : windowWidth / 2.0):F1} "
                            + $"bar=({bar.ActualWidth:F1},{bar.ActualHeight:F1})",
                            LogHelper.LogType.Trace);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[BarGeo] verify failed: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
        }

        /// <summary>窗口内长边锚点：把把手中心放在窗口正中。</summary>
        private static double LocalAnchor(double clientExtent, double headOffset)
            => clientExtent / 2.0 - headOffset;

        /// <summary>
        /// 是否应按 PPT 放映档落位。放映开始事件里 <see cref="IsInPPTPresentationMode"/> 要等
        /// UpdateSlideShowStatus 排进 UI 队列执行后才置位；这段窗口期若按桌面档计算，
        /// Core 会用陈旧的桌面拖拽坐标（pointDesktop）覆盖算好的位置，表现为
        /// “进了 PPT，工具栏却停在任务栏附近、没有居中”。用短生命周期的
        /// <see cref="_pptSlideShowBeginning"/> 覆盖这段窗口期。
        /// </summary>
        private bool IsPptPlacementScene => IsInPPTPresentationMode || _pptSlideShowBeginning;

        /// <summary>
        /// 当前应有的落位场景。折叠优先于模式判断：退出放映的窗口期内
        /// <see cref="IsInPPTPresentationMode"/> 可能还是过期值，不能拿它反推折叠。
        /// </summary>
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

        /// <summary>
        /// 把动作排到 UI 线程执行；已在线程上则直接执行。
        /// 浮动栏状态机（Margin、Visibility、侧边栏把手、折叠标志的观察）只在 UI 线程上合法：
        /// PPT 联动事件可能由 COM STA / 轮询线程 raise，处理器里第一个 await 之后的代码
        /// 还会丢掉 SynchronizationContext 落到线程池。在这些线程上访问浮动栏只会抛
        /// “另一个线程拥有该对象”，异常被吞掉后标志与外观就此脱节
        /// （日志里的“重设折叠位置失败”即由此而来）。
        /// </summary>
        /// <returns>是否已执行或已排入 UI 队列；Dispatcher 正在关闭时返回 false。</returns>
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

        /// <summary>
        /// 按场景落位。这是所有“把工具栏摆回某处”的常规入口：
        /// 折叠态下的展开请求会被拒绝，否则展开位会覆盖折叠位，
        /// 表现为“托盘显示收纳态、工具栏却停在屏幕里”。
        /// 请求 <see cref="FloatingBarPlacement.Folded"/> 时改为重建折叠外观。
        /// </summary>
        /// <param name="placement">目标场景。</param>
        /// <param name="skipAnimation">是否跳过动画直接落位（启动初始化、拖动预览）。</param>
        internal void ShowFloatingBar(FloatingBarPlacement placement, bool skipAnimation = false)
        {
            // 落位要写 Margin、跑动画，全是 UI 线程独占的状态；后台调用先排回 UI 线程再按原参数执行。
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

            // 折叠中/已折叠：正向边距会覆盖折叠位，宁可不摆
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

        /// <summary>
        /// 按当前状态修复/恢复落位：折叠态重设折叠位与把手并返回 true，
        /// 展开态按实时场景摆回位置并返回 false。
        /// 用它替换“先判折叠、再自己挑 60/100”的写法：那些判断只读一次标志，
        /// 而折叠往往在随后的 await 期间才完成。
        /// </summary>
        internal bool ApplyFloatingBarPlacementForCurrentMode(bool skipAnimation = false)
        {
            if (ReapplyFoldPositionIfFolded()) return true;
            ShowFloatingBar(CurrentFloatingBarPlacement, skipAnimation);
            return false;
        }

        /// <summary>
        /// 重置到默认位置（用户拖动过之后的“恢复默认”）：清掉保存的拖动坐标，再按场景居中。
        /// 折叠态下只重建折叠外观，不会把工具栏拉回屏幕。
        /// </summary>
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
            // 恢复默认位置即回到居中模式
            _floatingBarCenteredMode = true;

            if (placement == FloatingBarPlacement.PptExpanded)
                PureViewboxFloatingBarMarginAnimationInPPTMode();
            else
                PureViewboxFloatingBarMarginAnimationInDesktopMode();
        }
    }
}
