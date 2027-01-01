using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Point = System.Windows.Point;

namespace Ink_Canvas
{
    /// <summary>
    /// Issue #286 — 书写位置贴近边缘时显示"扩展画布"提示按钮。
    /// 按钮按最新输入点实时跟随，并从书写点向画布内侧偏移，避免固定贴边挡住文字。
    /// 首次进入白板后的第一次触发会在圆形按钮旁显示简短说明；扩展后保留主按钮，
    /// 并在其内侧提供逐次返回按钮。所有扩展和返回仍通过现有笔画/图片变换与历史管线提交。
    /// </summary>
    public partial class MainWindow
    {
        // 最近一次触发提示按钮的位置（画布坐标系）
        private Point? _edgeExpandHintAnchor;
        // 最近一次触发提示按钮的"扩展方向"（按钮所靠近的画布一侧）
        private EdgeExpandDirection _edgeExpandHintDirection = EdgeExpandDirection.None;
        // 自动隐藏计时器
        private DispatcherTimer _edgeExpandHintAutoHideTimer;
        // 按钮是否正在显示
        private bool _edgeExpandHintVisible;
        // 防重入：被外部模式切换、漫游、翻页等暂停
        private bool _edgeExpandHintSuspended;
        // 每次进入白板只展示一次文字说明，后续仅保留圆球按钮。
        private bool _edgeExpandHintIntroShownForBoardEntry;
        private bool _edgeExpandHintKeepIntroForSession;
        // 记录实际应用过的平移，返回时逐次精确逆转，兼容连续扩展和斜向扩展。
        private Stack<(EdgeExpandDirection Direction, double Dx, double Dy)> _edgeExpandExpansionHistory =
            new Stack<(EdgeExpandDirection Direction, double Dx, double Dy)>();

        /// <summary>提示按钮的扩展方向枚举（与按钮相对画布的位置一一对应）。</summary>
        internal enum EdgeExpandDirection
        {
            None,
            Left,
            Right,
            Top,
            Bottom,
            TopLeft,
            TopRight,
            BottomLeft,
            BottomRight
        }

        /// <summary>一次提示布局中的主按钮、伴生控件（首次说明或返回按钮）和整体 Popup 范围。</summary>
        internal readonly struct EdgeExpandHintLayout
        {
            public EdgeExpandHintLayout(Rect buttonBounds, Rect? companionBounds, Rect popupBounds)
            {
                ButtonBounds = buttonBounds;
                CompanionBounds = companionBounds;
                PopupBounds = popupBounds;
            }

            public Rect ButtonBounds { get; }
            public Rect? CompanionBounds { get; }
            public Rect PopupBounds { get; }

            public EdgeExpandHintLayout Offset(double dx, double dy)
            {
                var button = ButtonBounds;
                button.Offset(dx, dy);
                Rect? companion = null;
                if (CompanionBounds.HasValue)
                {
                    var value = CompanionBounds.Value;
                    value.Offset(dx, dy);
                    companion = value;
                }
                var popup = PopupBounds;
                popup.Offset(dx, dy);
                return new EdgeExpandHintLayout(button, companion, popup);
            }
        }

        /// <summary>
        /// 收笔后的兜底入口。实时输入路径已经按最新点更新；这里使用最后一个触点，
        /// 避免一笔从边缘写向内部后，按钮又跳回整笔最早触边的位置。
        /// </summary>
        internal void HandleEdgeExpandHintAfterStroke(IList<Point> strokePoints)
        {
            if (strokePoints == null || strokePoints.Count == 0) return;
            HandleEdgeExpandHintInputPoint(strokePoints[strokePoints.Count - 1]);
        }

        /// <summary>
        /// 书写按下/移动时共用的实时入口。只依据当前输入点判定，不向整笔历史回退。
        /// 小位移只续期不重排，减少高频 RawInput 下的布局开销和视觉抖动。
        /// </summary>
        internal void HandleEdgeExpandHintInputPoint(Point point)
        {
            try
            {
                if (inkCanvas == null || !IsLoaded || inkCanvas.ActualWidth <= 0 || inkCanvas.ActualHeight <= 0) return;
                if (!IsEdgeExpandHintEligible())
                {
                    if (_edgeExpandHintVisible) HideEdgeExpandHint();
                    return;
                }

                var width = inkCanvas.ActualWidth;
                var height = inkCanvas.ActualHeight;
                var threshold = ClampThreshold(Settings.Canvas.EdgeExpandThreshold);

                // 容差 2px：触点略出界时不触发；真正移回画布中央时立即收起。
                if (point.X < -2 || point.X > width + 2 || point.Y < -2 || point.Y > height + 2)
                {
                    HideEdgeExpandHint();
                    return;
                }

                var distLeft = point.X;
                var distRight = width - point.X;
                var distTop = point.Y;
                var distBottom = height - point.Y;
                var minEdgeDist = Math.Min(
                    Math.Min(distLeft, distRight),
                    Math.Min(distTop, distBottom));
                if (minEdgeDist >= threshold)
                {
                    HideEdgeExpandHint();
                    return;
                }

                var direction = ResolveEdgeDirection(distLeft, distRight, distTop, distBottom, threshold);
                if (_edgeExpandHintVisible
                    && _edgeExpandHintAnchor.HasValue
                    && _edgeExpandHintDirection == direction
                    && Distance(_edgeExpandHintAnchor.Value, point) < EdgeExpandHintRepositionThreshold)
                {
                    ResetEdgeExpandHintAutoHideTimer();
                    return;
                }

                bool shouldLog = !_edgeExpandHintVisible || _edgeExpandHintDirection != direction;
                _edgeExpandHintAnchor = point;
                _edgeExpandHintDirection = direction;
                ShowEdgeExpandHint(point, direction);
                ResetEdgeExpandHintAutoHideTimer();

                if (shouldLog)
                {
                    LogHelper.WriteLogToFile(
                        $"EdgeExpandHint 触发: dir={direction}, anchor=({point.X:F0},{point.Y:F0}), threshold={threshold:F0}, canvas={width:F0}x{height:F0}",
                        LogHelper.LogType.Info);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"边缘扩展提示判定失败: {ex.Message}", LogHelper.LogType.Warning);
                HideEdgeExpandHint();
            }
        }

        /// <summary>
        /// 当前是否允许触发边缘扩展提示。
        /// 仅排除真正会冲突的场景：设置关闭 / 仅白板模式启用但当前非白板 / 浮动栏已收起 / 工具选择不是笔 / 非墨水模式 / 图形绘制模式 / 漫游中 / 页面冻结 / 被显式暂停。
        /// </summary>
        private bool IsEdgeExpandHintEligible()
        {
            if (!Settings.Canvas.IsEnableEdgeExpandHint) return false;
            if (Settings.Canvas.IsEnableEdgeExpandHintWhiteboardOnly && !IsWhiteboardMode) return false;
            if (isFloatingBarFolded && !IsWhiteboardMode) return false;
            if (inkCanvas == null) return false;
            if (EdgeExpandHintPopup == null || EdgeExpandHintButton == null
                || EdgeExpandHintSurface == null || EdgeExpandHintLabel == null
                || EdgeExpandReturnButton == null) return false;
            if (IsBoardRoamingMode) return false;
            if (IsCurrentPageFrozen) return false;
            if (drawingShapeMode != 0) return false;
            // 原生湿墨水下笔工具的物理 EditingMode 为 None，因此以逻辑工具状态判定。
            bool isPenToolSelected = _currentToolMode == "pen" || _currentToolMode == "color";
            if (!isPenToolSelected && !(IsWhiteboardMode && _currentToolMode == "cursor")) return false;
            if (inkCanvas.EditingMode != InkCanvasEditingMode.Ink
                && inkCanvas.EditingMode != InkCanvasEditingMode.None)
                return false;
            if (_edgeExpandHintSuspended) return false;
            return true;
        }

        /// <summary>根据到四边的最小距离判定方向，靠近角时给出 45° 斜向。</summary>
        private static EdgeExpandDirection ResolveEdgeDirection(
            double distLeft, double distRight, double distTop, double distBottom, double threshold)
        {
            var onLeft = distLeft <= threshold;
            var onRight = distRight <= threshold;
            var onTop = distTop <= threshold;
            var onBottom = distBottom <= threshold;

            var cornerCount = (onLeft ? 1 : 0) + (onRight ? 1 : 0) + (onTop ? 1 : 0) + (onBottom ? 1 : 0);
            if (cornerCount >= 2)
            {
                if (onLeft && onTop) return EdgeExpandDirection.TopLeft;
                if (onRight && onTop) return EdgeExpandDirection.TopRight;
                if (onLeft && onBottom) return EdgeExpandDirection.BottomLeft;
                if (onRight && onBottom) return EdgeExpandDirection.BottomRight;
            }

            var minDist = Math.Min(Math.Min(distLeft, distRight), Math.Min(distTop, distBottom));
            if (minDist == distLeft) return EdgeExpandDirection.Left;
            if (minDist == distRight) return EdgeExpandDirection.Right;
            if (minDist == distTop) return EdgeExpandDirection.Top;
            return EdgeExpandDirection.Bottom;
        }

        private const double EdgeExpandHintEdgeMargin = 6;
        private const double EdgeExpandHintUiGap = 8;
        private const double EdgeExpandHintButtonSize = 40;
        private const double EdgeExpandHintAnchorOffset = 56;
        private const double EdgeExpandHintRepositionThreshold = 8;

        /// <summary>
        /// 将圆球放到最新书写点的画布内侧，并把首次说明/返回按钮紧邻放在主按钮更内侧。
        /// 整组统一夹取到可视画布内，保持两者的间距，不分别夹取导致按钮重叠。
        /// </summary>
        internal static EdgeExpandHintLayout ComputeEdgeExpandHintLayout(
            Point anchor, EdgeExpandDirection direction, double canvasW, double canvasH,
            Size companionSize, bool hasCompanion)
        {
            var inward = GetEdgeExpandInwardVector(direction);
            var buttonCenter = anchor + inward * EdgeExpandHintAnchorOffset;
            var button = new Rect(
                buttonCenter.X - EdgeExpandHintButtonSize / 2,
                buttonCenter.Y - EdgeExpandHintButtonSize / 2,
                EdgeExpandHintButtonSize, EdgeExpandHintButtonSize);

            Rect? companion = null;
            if (hasCompanion)
            {
                // 斜向时同时满足两个轴的净间距，不能只按投影宽度计算，否则两个矩形会相交。
                double centerDistance = 0;
                if (Math.Abs(inward.X) > 0.001)
                {
                    centerDistance = Math.Max(centerDistance,
                        (EdgeExpandHintButtonSize / 2 + companionSize.Width / 2 + EdgeExpandHintUiGap)
                        / Math.Abs(inward.X));
                }
                if (Math.Abs(inward.Y) > 0.001)
                {
                    centerDistance = Math.Max(centerDistance,
                        (EdgeExpandHintButtonSize / 2 + companionSize.Height / 2 + EdgeExpandHintUiGap)
                        / Math.Abs(inward.Y));
                }
                var companionCenter = buttonCenter + inward * centerDistance;
                companion = new Rect(
                    companionCenter.X - companionSize.Width / 2,
                    companionCenter.Y - companionSize.Height / 2,
                    companionSize.Width, companionSize.Height);
            }

            var popup = button;
            if (companion.HasValue) popup.Union(companion.Value);
            double oldX = popup.X;
            double oldY = popup.Y;
            popup.X = ClampHintX(popup.X, canvasW, popup.Width);
            popup.Y = ClampHintY(popup.Y, canvasH, popup.Height);
            double shiftX = popup.X - oldX;
            double shiftY = popup.Y - oldY;
            button.Offset(shiftX, shiftY);
            if (companion.HasValue)
            {
                var value = companion.Value;
                value.Offset(shiftX, shiftY);
                companion = value;
            }
            return new EdgeExpandHintLayout(button, companion, popup);
        }

        private static Vector GetEdgeExpandInwardVector(EdgeExpandDirection direction)
        {
            double diagonal = 1 / Math.Sqrt(2);
            switch (direction)
            {
                case EdgeExpandDirection.Left: return new Vector(1, 0);
                case EdgeExpandDirection.Right: return new Vector(-1, 0);
                case EdgeExpandDirection.Top: return new Vector(0, 1);
                case EdgeExpandDirection.Bottom: return new Vector(0, -1);
                case EdgeExpandDirection.TopLeft: return new Vector(diagonal, diagonal);
                case EdgeExpandDirection.TopRight: return new Vector(-diagonal, diagonal);
                case EdgeExpandDirection.BottomLeft: return new Vector(diagonal, -diagonal);
                case EdgeExpandDirection.BottomRight: return new Vector(-diagonal, -diagonal);
                default: return new Vector(0, 0);
            }
        }

        /// <summary>计算并显示跟随输入点的圆球按钮组，同时避让现有工具栏和通知区域。</summary>
        private Stack<(EdgeExpandDirection Direction, double Dx, double Dy)> ExpansionHistory
            => _edgeExpandExpansionHistory ??= new Stack<(EdgeExpandDirection Direction, double Dx, double Dy)>();

        private void ShowEdgeExpandHint(Point anchor, EdgeExpandDirection direction)
        {
            _edgeExpandHintAnchor = anchor;
            _edgeExpandHintDirection = direction;
            var canvasW = inkCanvas.ActualWidth;
            var canvasH = inkCanvas.ActualHeight;
            bool hasExpansionHistory = ExpansionHistory.Count > 0;
            bool showIntro = IsWhiteboardMode && !hasExpansionHistory
                && (!_edgeExpandHintIntroShownForBoardEntry || _edgeExpandHintKeepIntroForSession);
            if (showIntro) _edgeExpandHintKeepIntroForSession = true;

            UpdateEdgeExpandHintChevron(EdgeExpandHintButton, direction);
            EdgeExpandHintButton.Visibility = Visibility.Visible;
            EdgeExpandHintLabel.Visibility = showIntro ? Visibility.Visible : Visibility.Collapsed;
            EdgeExpandReturnButton.Visibility = hasExpansionHistory ? Visibility.Visible : Visibility.Collapsed;

            var companionSize = new Size(EdgeExpandHintButtonSize, EdgeExpandHintButtonSize);
            if (hasExpansionHistory)
            {
                var last = ExpansionHistory.Peek();
                UpdateEdgeExpandHintChevron(
                    EdgeExpandReturnButton, GetOppositeEdgeExpandDirection(last.Direction));
            }
            else if (showIntro)
            {
                EdgeExpandHintLabel.Measure(new Size(220, double.PositiveInfinity));
                if (EdgeExpandHintLabel.DesiredSize.Width > 0 && EdgeExpandHintLabel.DesiredSize.Height > 0)
                    companionSize = EdgeExpandHintLabel.DesiredSize;
            }

            var layout = ComputeEdgeExpandHintLayout(
                anchor, direction, canvasW, canvasH, companionSize, showIntro || hasExpansionHistory);
            var resolvedBounds = ResolveEdgeExpandHintOverlap(
                layout.PopupBounds, direction, canvasW, canvasH);
            layout = layout.Offset(
                resolvedBounds.X - layout.PopupBounds.X,
                resolvedBounds.Y - layout.PopupBounds.Y);

            EdgeExpandHintPopup.HorizontalOffset = layout.PopupBounds.X;
            EdgeExpandHintPopup.VerticalOffset = layout.PopupBounds.Y;
            EdgeExpandHintSurface.Width = layout.PopupBounds.Width;
            EdgeExpandHintSurface.Height = layout.PopupBounds.Height;
            System.Windows.Controls.Canvas.SetLeft(EdgeExpandHintButton, layout.ButtonBounds.X - layout.PopupBounds.X);
            System.Windows.Controls.Canvas.SetTop(EdgeExpandHintButton, layout.ButtonBounds.Y - layout.PopupBounds.Y);
            if (layout.CompanionBounds.HasValue)
            {
                var companion = layout.CompanionBounds.Value;
                var companionElement = hasExpansionHistory
                    ? (FrameworkElement)EdgeExpandReturnButton
                    : EdgeExpandHintLabel;
                System.Windows.Controls.Canvas.SetLeft(companionElement, companion.X - layout.PopupBounds.X);
                System.Windows.Controls.Canvas.SetTop(companionElement, companion.Y - layout.PopupBounds.Y);
            }

            EdgeExpandHintPopup.IsOpen = true;
            _edgeExpandHintVisible = true;
            if (showIntro) _edgeExpandHintIntroShownForBoardEntry = true;
        }

        /// <summary>优先沿边切向避让，再尝试进一步向内侧移动，避免遮挡工具栏。</summary>
        private Rect ResolveEdgeExpandHintOverlap(
            Rect preferred, EdgeExpandDirection direction, double canvasW, double canvasH)
        {
            var regions = GetEdgeExpandHintBlockedRegions();
            if (regions.Count == 0 || !IntersectsAny(preferred, regions)) return preferred;

            foreach (var candidate in BuildEdgeExpandHintEscapeCandidates(preferred, direction, canvasW, canvasH))
            {
                if (!IntersectsAny(candidate, regions)) return candidate;
            }
            return preferred;
        }

        private static List<Rect> BuildEdgeExpandHintEscapeCandidates(
            Rect preferred, EdgeExpandDirection direction, double canvasW, double canvasH)
        {
            var list = new List<Rect>();
            bool verticalEdge = direction == EdgeExpandDirection.Left || direction == EdgeExpandDirection.Right;
            bool horizontalEdge = direction == EdgeExpandDirection.Top || direction == EdgeExpandDirection.Bottom;
            var inward = GetEdgeExpandInwardVector(direction);

            if (verticalEdge || horizontalEdge)
            {
                double slide = (verticalEdge ? preferred.Height : preferred.Width) + EdgeExpandHintUiGap;
                for (int i = 1; i <= 3; i++)
                {
                    foreach (double delta in new[] { -slide * i, slide * i })
                    {
                        list.Add(verticalEdge
                            ? OffsetAndClampHintRect(preferred, 0, delta, canvasW, canvasH)
                            : OffsetAndClampHintRect(preferred, delta, 0, canvasW, canvasH));
                    }
                }

                double inwardStep = Math.Min(
                    verticalEdge ? preferred.Width : preferred.Height,
                    EdgeExpandHintAnchorOffset);
                list.Add(OffsetAndClampHintRect(
                    preferred, inward.X * inwardStep, inward.Y * inwardStep, canvasW, canvasH));
            }
            else
            {
                double stepX = Math.Min(preferred.Width, EdgeExpandHintAnchorOffset);
                double stepY = Math.Min(preferred.Height, EdgeExpandHintAnchorOffset);
                list.Add(OffsetAndClampHintRect(preferred, inward.X * stepX, 0, canvasW, canvasH));
                list.Add(OffsetAndClampHintRect(preferred, 0, inward.Y * stepY, canvasW, canvasH));
                list.Add(OffsetAndClampHintRect(preferred, inward.X * stepX, inward.Y * stepY, canvasW, canvasH));
            }
            return list;
        }

        private static Rect OffsetAndClampHintRect(
            Rect preferred, double dx, double dy, double canvasW, double canvasH)
        {
            return new Rect(
                ClampHintX(preferred.X + dx, canvasW, preferred.Width),
                ClampHintY(preferred.Y + dy, canvasH, preferred.Height),
                preferred.Width, preferred.Height);
        }

        /// <summary>收集当前可见的、可能与提示按钮重叠的 UI 区域（画布坐标系）。</summary>
        private List<Rect> GetEdgeExpandHintBlockedRegions()
        {
            var regions = new List<Rect>();
            if (inkCanvas == null) return regions;

            AddBlockedRegion(ViewboxFloatingBar, regions);
            AddBlockedRegion(IdleMiniBar, regions);
            AddBlockedRegion(BlackboardLeftSide, regions);
            AddBlockedRegion(BlackboardCenterSide, regions);
            AddBlockedRegion(BlackboardRightSide, regions);
            AddBlockedRegion(LeftSidePanelForPPTNavigation, regions);
            AddBlockedRegion(RightSidePanelForPPTNavigation, regions);
            AddBlockedRegion(LeftBottomPanelForPPTNavigation, regions);
            AddBlockedRegion(RightBottomPanelForPPTNavigation, regions);
            AddBlockedRegion(GridNotifications, regions);
            return regions;
        }

        /// <summary>把可见 UI 元素的边界换算到画布坐标系并加入遮挡区列表（外扩 4px 安全间隙）。</summary>
        private void AddBlockedRegion(FrameworkElement element, List<Rect> regions)
        {
            if (element == null || element.Visibility != Visibility.Visible) return;
            if (element.ActualWidth < 1 || element.ActualHeight < 1) return;
            try
            {
                var topLeft = element.TranslatePoint(new Point(0, 0), inkCanvas);
                var bottomRight = element.TranslatePoint(new Point(element.ActualWidth, element.ActualHeight), inkCanvas);
                if (double.IsNaN(topLeft.X) || double.IsNaN(topLeft.Y) ||
                    double.IsNaN(bottomRight.X) || double.IsNaN(bottomRight.Y)) return;
                var rect = new Rect(topLeft, bottomRight);
                rect.Inflate(4, 4);
                regions.Add(rect);
            }
            catch
            {
                // ignored
            }
        }

        private static bool IntersectsAny(Rect rect, List<Rect> regions)
        {
            foreach (var r in regions)
            {
                if (rect.IntersectsWith(r)) return true;
            }
            return false;
        }

        private static double ClampHintX(double value, double canvasW, double width)
            => Clamp(value, EdgeExpandHintEdgeMargin,
                Math.Max(EdgeExpandHintEdgeMargin, canvasW - width - EdgeExpandHintEdgeMargin));

        private static double ClampHintY(double value, double canvasH, double height)
            => Clamp(value, EdgeExpandHintEdgeMargin,
                Math.Max(EdgeExpandHintEdgeMargin, canvasH - height - EdgeExpandHintEdgeMargin));

        /// <summary>纯折角图标（类似 &gt;），不含箭杆；返回按钮使用相反角度指向回退方向。</summary>
        internal static System.Windows.Shapes.Path BuildEdgeExpandHintChevron(EdgeExpandDirection direction)
        {
            var chevronGeometry = new PathGeometry(new[]
            {
                new PathFigure(new Point(-4, -6), new PathSegment[]
                {
                    new LineSegment(new Point(3, 0), true),
                    new LineSegment(new Point(-4, 6), true)
                }, false)
            });
            chevronGeometry.Freeze();
            var chevron = new System.Windows.Shapes.Path
            {
                Width = 18,
                Height = 18,
                Stretch = Stretch.Uniform,
                Data = chevronGeometry,
                StrokeThickness = 2.2,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                Fill = Brushes.Transparent,
                IsHitTestVisible = false,
                Stroke = Brushes.White,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(GetEdgeExpandChevronAngle(direction))
            };
            return chevron;
        }

        private static void UpdateEdgeExpandHintChevron(Button button, EdgeExpandDirection direction)
        {
            if (button.Content is not System.Windows.Shapes.Path icon)
            {
                icon = BuildEdgeExpandHintChevron(direction);
                button.Content = icon;
                // 直接绑定宿主按钮的 Foreground，避免独立 Popup 视觉根下的 DynamicResource 查找丢失。
                icon.SetBinding(System.Windows.Shapes.Shape.StrokeProperty,
                    new System.Windows.Data.Binding(nameof(Button.Foreground)) { Source = button });
            }
            else
            {
                ((RotateTransform)icon.RenderTransform).Angle = GetEdgeExpandChevronAngle(direction);
            }
        }

        internal static double GetEdgeExpandChevronAngle(EdgeExpandDirection direction)
        {
            switch (direction)
            {
                case EdgeExpandDirection.Left: return 180;
                case EdgeExpandDirection.Right: return 0;
                case EdgeExpandDirection.Top: return -90;
                case EdgeExpandDirection.Bottom: return 90;
                case EdgeExpandDirection.TopLeft: return -135;
                case EdgeExpandDirection.TopRight: return -45;
                case EdgeExpandDirection.BottomLeft: return 135;
                case EdgeExpandDirection.BottomRight: return 45;
                default: return 0;
            }
        }

        internal static EdgeExpandDirection GetOppositeEdgeExpandDirection(EdgeExpandDirection direction)
        {
            switch (direction)
            {
                case EdgeExpandDirection.Left: return EdgeExpandDirection.Right;
                case EdgeExpandDirection.Right: return EdgeExpandDirection.Left;
                case EdgeExpandDirection.Top: return EdgeExpandDirection.Bottom;
                case EdgeExpandDirection.Bottom: return EdgeExpandDirection.Top;
                case EdgeExpandDirection.TopLeft: return EdgeExpandDirection.BottomRight;
                case EdgeExpandDirection.TopRight: return EdgeExpandDirection.BottomLeft;
                case EdgeExpandDirection.BottomLeft: return EdgeExpandDirection.TopRight;
                case EdgeExpandDirection.BottomRight: return EdgeExpandDirection.TopLeft;
                default: return EdgeExpandDirection.None;
            }
        }

        /// <summary>隐藏提示但默认保留扩展记录，自动隐藏后再次触发仍可返回。</summary>
        internal void HideEdgeExpandHint(bool clearExpansionHistory = false)
        {
            try
            {
                if (EdgeExpandHintPopup != null) EdgeExpandHintPopup.IsOpen = false;
            }
            catch
            {
                // ignored
            }
            _edgeExpandHintVisible = false;
            _edgeExpandHintAnchor = null;
            _edgeExpandHintDirection = EdgeExpandDirection.None;
            _edgeExpandHintKeepIntroForSession = false;
            if (clearExpansionHistory) ExpansionHistory?.Clear();
            StopEdgeExpandHintAutoHideTimer();
        }

        /// <summary>每次进入白板调用：重置首次文字说明，并清除不适用于新会话的返回记录。</summary>
        internal void ResetEdgeExpandHintForBoardEntry()
        {
            _edgeExpandHintIntroShownForBoardEntry = false;
            HideEdgeExpandHint(clearExpansionHistory: true);
        }

        private void ResetEdgeExpandHintAutoHideTimer()
        {
            StopEdgeExpandHintAutoHideTimer();
            if (Settings.Canvas.EdgeExpandAutoHideMs <= 0) return;
            if (_edgeExpandHintAutoHideTimer == null)
            {
                _edgeExpandHintAutoHideTimer = new DispatcherTimer(DispatcherPriority.Background)
                {
                    Interval = TimeSpan.FromMilliseconds(Settings.Canvas.EdgeExpandAutoHideMs)
                };
                _edgeExpandHintAutoHideTimer.Tick += (_, _) =>
                {
                    _edgeExpandHintAutoHideTimer.Stop();
                    HideEdgeExpandHint();
                };
            }
            else
            {
                _edgeExpandHintAutoHideTimer.Interval = TimeSpan.FromMilliseconds(Settings.Canvas.EdgeExpandAutoHideMs);
            }
            _edgeExpandHintAutoHideTimer.Start();
        }

        private void StopEdgeExpandHintAutoHideTimer()
        {
            _edgeExpandHintAutoHideTimer?.Stop();
        }

        private void EdgeExpandHintButton_MouseEnter(object sender, MouseEventArgs e)
        {
            StopEdgeExpandHintAutoHideTimer();
        }

        private void EdgeExpandHintButton_MouseLeave(object sender, MouseEventArgs e)
        {
            ResetEdgeExpandHintAutoHideTimer();
        }

        /// <summary>扩展后主按钮不关闭；记录实际平移并紧邻显示返回按钮，支持继续扩展。</summary>
        private void EdgeExpandHintButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (IsCurrentPageFrozen)
                {
                    TryBlockFrozenPageMutation("扩展画布");
                    HideEdgeExpandHint();
                    return;
                }

                var direction = _edgeExpandHintDirection;
                if (direction == EdgeExpandDirection.None || !_edgeExpandHintAnchor.HasValue)
                {
                    HideEdgeExpandHint();
                    return;
                }

                var step = ClampTranslateStep(Settings.Canvas.EdgeExpandTranslateStep);
                var (dx, dy) = DirectionToDelta(direction, step);
                ApplyEdgeExpandTranslation(dx, dy);
                ExpansionHistory.Push((direction, dx, dy));
                MarkCurrentPageInkChanged();
                ShowEdgeExpandHint(_edgeExpandHintAnchor.Value, direction);
                ResetEdgeExpandHintAutoHideTimer();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"边缘扩展操作失败: {ex.Message}", LogHelper.LogType.Error);
                HideEdgeExpandHint();
            }
        }

        /// <summary>逐次逆转最近一次扩展；主扩展按钮始终保留，全部返回后仅隐藏返回按钮。</summary>
        private void EdgeExpandReturnButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (IsCurrentPageFrozen)
                {
                    TryBlockFrozenPageMutation("扩展画布");
                    HideEdgeExpandHint();
                    return;
                }
                if (ExpansionHistory.Count == 0
                    || !_edgeExpandHintAnchor.HasValue
                    || _edgeExpandHintDirection == EdgeExpandDirection.None)
                {
                    HideEdgeExpandHint();
                    return;
                }

                var last = ExpansionHistory.Peek();
                ApplyEdgeExpandTranslation(-last.Dx, -last.Dy);
                ExpansionHistory.Pop();
                MarkCurrentPageInkChanged();
                ShowEdgeExpandHint(_edgeExpandHintAnchor.Value, _edgeExpandHintDirection);
                ResetEdgeExpandHintAutoHideTimer();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"边缘扩展返回操作失败: {ex.Message}", LogHelper.LogType.Error);
                HideEdgeExpandHint();
            }
        }

        /// <summary>把方向 + 步长映射成平移向量 dx/dy（坐标轴：右正、下正）。</summary>
        internal static (double dx, double dy) DirectionToDelta(EdgeExpandDirection direction, double step)
        {
            // 按钮指向画布外侧 → 内容向另一侧平移，为当前书写位置腾出空间。
            switch (direction)
            {
                case EdgeExpandDirection.Left: return (step, 0);
                case EdgeExpandDirection.Right: return (-step, 0);
                case EdgeExpandDirection.Top: return (0, step);
                case EdgeExpandDirection.Bottom: return (0, -step);
                case EdgeExpandDirection.TopLeft: return (step / Math.Sqrt(2), step / Math.Sqrt(2));
                case EdgeExpandDirection.TopRight: return (-step / Math.Sqrt(2), step / Math.Sqrt(2));
                case EdgeExpandDirection.BottomLeft: return (step / Math.Sqrt(2), -step / Math.Sqrt(2));
                case EdgeExpandDirection.BottomRight: return (-step / Math.Sqrt(2), -step / Math.Sqrt(2));
                default: return (0, 0);
            }
        }

        /// <summary>
        /// 一次性平移所有 stroke 和 inkCanvas.Children 上的图片/媒体元素。
        /// 同时写入时间机器历史，支持撤销。
        /// 关键：每个 stroke.Transform 都包在 try/catch 里，防止单个坏笔画让画布卡死。
        /// </summary>
        private void ApplyEdgeExpandTranslation(double dx, double dy)
        {
            if (Math.Abs(dx) < 0.01 && Math.Abs(dy) < 0.01) return;

            var matrix = Matrix.Identity;
            matrix.Translate(dx, dy);

            var history = new Dictionary<Stroke, Tuple<StylusPointCollection, StylusPointCollection>>();
            Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>> geometryHistory = null;
            bool previousApplying = _isApplyingCanvasGesture;
            _isApplyingCanvasGesture = true;
            _gpuInkHost?.BeginBatchUpdate();
            try
            {
                foreach (var stroke in inkCanvas.Strokes)
                {
                    if (stroke == null) continue;
                    StylusPointCollection oldPoints = null;
                    StylusPointCollection newPoints = null;
                    Geometry oldGeom = stroke is FilledGlyphStroke gBefore ? gBefore.GlyphGeometry : null;
                    try
                    {
                        oldPoints = stroke.StylusPoints.Clone();
                        stroke.Transform(matrix, false);
                        newPoints = stroke.StylusPoints.Clone();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"边缘扩展平移单个笔画失败: {ex.Message}", LogHelper.LogType.Warning);
                        continue;
                    }
                    history[stroke] = Tuple.Create(oldPoints, newPoints);
                    if (stroke is FilledGlyphStroke gAfter && oldGeom != null && gAfter.GlyphGeometry != null)
                    {
                        geometryHistory ??= new Dictionary<FilledGlyphStroke, Tuple<Geometry, Geometry>>();
                        geometryHistory[gAfter] = Tuple.Create(oldGeom, gAfter.GlyphGeometry);
                    }
                }
            }
            finally
            {
                _gpuInkHost?.EndBatchUpdate(flushImmediately: true);
                _isApplyingCanvasGesture = previousApplying;
            }

            try
            {
                TransformCanvasImages(matrix);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"边缘扩展平移图片失败: {ex.Message}", LogHelper.LogType.Warning);
            }

            if (history.Count > 0 || geometryHistory?.Count > 0)
            {
                try
                {
                    timeMachine.CommitStrokeManipulationHistory(history, null, null, geometryHistory);
                    foreach (var entry in history)
                        StrokeInitialHistory[entry.Key] = entry.Value.Item2;
                    if (geometryHistory != null)
                        foreach (var entry in geometryHistory)
                            StrokeInitialGeometryHistory[entry.Key] = entry.Value.Item2;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"边缘扩展写入时间机器失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
        }

        /// <summary>模式切换 / 关闭批注 / 翻页时调用，强制隐藏并清空状态。</summary>
        internal void SuspendAndHideEdgeExpandHint()
        {
            _edgeExpandHintSuspended = true;
            HideEdgeExpandHint(clearExpansionHistory: true);
        }

        /// <summary>恢复提示功能（在切回白板并允许书写时调用）。</summary>
        internal void ResumeEdgeExpandHint()
        {
            _edgeExpandHintSuspended = false;
        }

        private static double Clamp(double value, double min, double max)
        {
            if (value < min) return min;
            if (value > max) return max;
            return value;
        }

        private static double ClampThreshold(double value)
        {
            return Clamp(value <= 0 ? 60 : value, 10, 400);
        }

        private static double ClampTranslateStep(double value)
        {
            return Clamp(value <= 0 ? 220 : value, 20, 2000);
        }

        private static double Distance(Point a, Point b)
        {
            var dx = a.X - b.X;
            var dy = a.Y - b.Y;
            return Math.Sqrt(dx * dx + dy * dy);
        }
    }
}
