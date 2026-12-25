using Ink_Canvas.Helpers;
using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    /// <summary>
    /// 浮动工具栏几何排障日志（纯诊断，不参与任何决策、不改任何状态）。
    /// 把「窗口 HWND 矩形 / 工具栏屏幕位置 / 把手屏幕位置 / Margin 真值」按时间顺序落盘，
    /// 用来定位"居中时跳动""换边偏 1px"这类只能用眼睛描述的位置问题。
    /// </summary>
    /// <remarks>
    /// why 不直接用 LogHelper：它每行都要抓调用栈、重开文件、扫一遍 Logs 目录，实测 9~10ms/行；
    /// 这里要按帧记录，逐帧走它会把要诊断的动画本身拖出卡顿（诊断工具制造出被诊断的症状）。
    /// 所以这里只往 StringBuilder 里追加，250ms 才落一次盘，单文件上限 60000 行；
    /// 完全相同的连续行（间隔 &lt;100ms）折叠成一行，避免 60fps 的逐帧快照把额度刷满。
    /// 开关沿用 ToolbarRegistry.MotionTrace 那个：程序根目录存在 toolbar_motion_trace.flag。
    /// </remarks>
    public partial class MainWindow
    {
        private const int FloatingBarTraceMaxLines = 60000;

        /// <summary>连续相同内容的折叠窗口（毫秒）：同一行在窗口内重复只记一次。</summary>
        private const int FloatingBarTraceDuplicateWindowMs = 100;

        private static readonly StringBuilder _floatingBarTracePending = new StringBuilder(16384);
        private static readonly object _floatingBarTraceLock = new object();
        private static readonly DateTime _floatingBarTraceStart = DateTime.Now;
        private static DispatcherTimer _floatingBarTraceTimer;
        private static bool _floatingBarTraceProbed;
        private static bool _floatingBarTraceEnabled;
        private static string _floatingBarTracePath;
        private static int _floatingBarTraceLines;
        private static string _floatingBarTraceLastMessage;
        private static long _floatingBarTraceLastTicks;
        private static int _floatingBarTraceRepeatCount;

        /// <summary>是否在记录几何日志：程序根目录有 toolbar_motion_trace.flag 时为 true。</summary>
        internal bool IsFloatingBarTraceEnabled
        {
            get
            {
                if (_floatingBarTraceProbed) return _floatingBarTraceEnabled;
                _floatingBarTraceProbed = true;

                try
                {
                    if (!File.Exists(Path.Combine(App.RootPath, "toolbar_motion_trace.flag")))
                        return false;

                    string logDir = AppPaths.GetDiagnosticLogsDirectory(App.RootPath);
                    Directory.CreateDirectory(logDir);
                    _floatingBarTracePath = Path.Combine(logDir,
                        $"BarTrace_{_floatingBarTraceStart:yyyy-MM-dd_HH-mm-ss}.log");
                    File.AppendAllText(_floatingBarTracePath,
                        $"# 浮动工具栏几何跟踪 启动={_floatingBarTraceStart:yyyy-MM-dd HH:mm:ss} 程序={App.RootPath}"
                        + Environment.NewLine
                        + "# 列说明：win=HWND屏幕像素(左上+尺寸)；winDip=窗口申请的DIP尺寸；"
                        + "bar=工具栏左上屏幕像素(含居中跟随/弹簧位移)；barDip=工具栏布局尺寸；"
                        + "head=把手中心屏幕像素；margin=FloatingBarTargetMargin 布局真值；"
                        + "coord=(竖排?, 把手在末端?, 居中模式?)；shift=居中跟随当前补偿量"
                        + Environment.NewLine);
                    _floatingBarTraceEnabled = true;
                }
                catch
                {
                    _floatingBarTraceEnabled = false;
                }

                return _floatingBarTraceEnabled;
            }
        }

        /// <summary>记一行：时间 + 内容，只追加到内存缓冲，到点统一落盘。</summary>
        internal void FloatingBarTrace(string message)
        {
            if (!IsFloatingBarTraceEnabled) return;
            if (_floatingBarTraceLines >= FloatingBarTraceMaxLines) return;

            lock (_floatingBarTraceLock)
            {
                if (_floatingBarTraceLines >= FloatingBarTraceMaxLines) return;

                // 逐帧重复的同一行（60fps 的 extent-frame 最常见）按 100ms 窗口折叠：
                // 窗口内只记第一行，折叠数补在下一行不同内容之前，避免把 60000 行额度
                // 全刷在没有信息量的重复快照上（用户侧 8 分钟就撞到上限，后半段无记录）。
                long now = Environment.TickCount64;
                if (string.Equals(message, _floatingBarTraceLastMessage, StringComparison.Ordinal) &&
                    now - _floatingBarTraceLastTicks < FloatingBarTraceDuplicateWindowMs)
                {
                    _floatingBarTraceRepeatCount++;
                    return;
                }

                if (_floatingBarTraceRepeatCount > 0)
                {
                    _floatingBarTracePending
                        .Append("# 上一行内容相同，已折叠 ")
                        .Append(_floatingBarTraceRepeatCount)
                        .Append(" 行")
                        .Append(Environment.NewLine);
                    _floatingBarTraceRepeatCount = 0;
                }

                _floatingBarTraceLastMessage = message;
                _floatingBarTraceLastTicks = now;
                _floatingBarTraceLines++;
                _floatingBarTracePending
                    .Append(DateTime.Now.ToString("HH:mm:ss.fff"))
                    .Append(' ')
                    .Append(message)
                    .Append(Environment.NewLine);

                if (_floatingBarTraceLines == FloatingBarTraceMaxLines)
                    _floatingBarTracePending.Append("# 已到行数上限，停止记录").Append(Environment.NewLine);
            }

            EnsureFloatingBarTraceTimer();
        }

        /// <summary>记一行快照：tag + 三处真实坐标。</summary>
        internal void FloatingBarTraceSnapshot(string tag)
        {
            if (!IsFloatingBarTraceEnabled) return;
            FloatingBarTrace(tag + " " + FloatingBarGeoSnapshot());
        }

        private void EnsureFloatingBarTraceTimer()
        {
            if (_floatingBarTraceTimer != null) return;

            try
            {
                var timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
                {
                    Interval = TimeSpan.FromMilliseconds(250)
                };
                timer.Tick += (sender, args) => FlushFloatingBarTrace();
                _floatingBarTraceTimer = timer;
                timer.Start();
            }
            catch
            {
                // 拿不到 Dispatcher（关窗期间）就放弃这次记录，绝不能把异常带到几何路径上。
            }
        }

        private void FlushFloatingBarTrace()
        {
            string text = null;
            lock (_floatingBarTraceLock)
            {
                if (_floatingBarTracePending.Length > 0)
                {
                    text = _floatingBarTracePending.ToString();
                    _floatingBarTracePending.Clear();
                }
            }

            if (text == null || _floatingBarTracePath == null) return;

            try
            {
                File.AppendAllText(_floatingBarTracePath, text);
            }
            catch
            {
                // 写不进去就算了：诊断日志不能影响工具栏本身。
            }
        }

        /// <summary>
        /// 此刻窗口 / 工具栏 / 把手三处的真实屏幕坐标拼成一行。
        /// 三处分开记的意义：窗口动了而工具栏没动 = 窗口挪偏了；工具栏动了而把手没动 = 内容在窗口里滑动。
        /// </summary>
        internal string FloatingBarGeoSnapshot()
        {
            try
            {
                var window = _floatingToolbarWindow;

                string win = "win=?";
                string winDip = "winDip=?";
                if (window != null)
                {
                    if (window.TryGetBarWindowRectPx(out int wx, out int wy, out int ww, out int wh))
                        win = $"win=({wx},{wy} {ww}x{wh})";
                    else if (window.TryGetBarWindowPositionPx(out int px, out int py))
                        win = $"win=({px},{py} ?)";

                    winDip = $"winDip=({window.ClientWidth:F1},{window.ClientHeight:F1})";
                }

                string bar = "bar=?";
                try
                {
                    var viewbox = ViewboxFloatingBar;
                    if (viewbox != null && viewbox.ActualWidth > 0 && viewbox.ActualHeight > 0)
                    {
                        var p = viewbox.PointToScreen(new Point(0, 0));
                        bar = $"bar=({p.X:F1},{p.Y:F1}) barDip=({viewbox.ActualWidth:F1},{viewbox.ActualHeight:F1})";
                    }
                }
                catch
                {
                }

                string head = "head=?";
                if (TryGetFloatingBarHeadScreenPoint(out Point headPx))
                    head = $"head=({headPx.X:F1},{headPx.Y:F1})";

                var margin = FloatingBarTargetMargin;
                return $"{win} {winDip} {bar} {head} margin=({margin.Left:F1},{margin.Top:F1}) "
                    + $"coord=(v={IsVerticalToolbar},headAtEnd={FloatingBarHeadAtEnd},centered={_floatingBarCenteredMode}) "
                    + $"shift={_floatingBarCenterFollowAppliedShift:F2}";
            }
            catch (Exception ex)
            {
                return "snapshot-failed:" + ex.Message;
            }
        }

        /// <summary>把手中心在长轴上的屏幕位置（真实渲染口径）。</summary>
        private bool TryGetFloatingBarHeadScreenAxis(bool vertical, out double axis)
        {
            axis = 0;
            if (!TryGetFloatingBarHeadScreenPoint(out Point point)) return false;
            axis = vertical ? point.Y : point.X;
            return double.IsFinite(axis);
        }

        /// <summary>把变换描述成一行短文本（诊断用）。</summary>
        private static string DescribeFloatingBarTransform(Transform transform)
        {
            try
            {
                switch (transform)
                {
                    case null:
                        return "null";
                    case TranslateTransform translate:
                        return $"translate({translate.X:F2},{translate.Y:F2})";
                    case ScaleTransform scale:
                        return $"scale({scale.ScaleX:F3},{scale.ScaleY:F3})";
                    case TransformGroup group:
                        string text = "group[" + group.Children.Count + "]";
                        int limit = Math.Min(4, group.Children.Count);
                        for (int i = 0; i < limit; i++)
                            text += "(" + DescribeFloatingBarTransform(group.Children[i]) + ")";
                        return text;
                    case MatrixTransform matrix:
                        return $"matrix(M11={matrix.Matrix.M11:F3},OffsetX={matrix.Matrix.OffsetX:F2})";
                    default:
                        return transform.GetType().Name;
                }
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>
        /// 换边态补偿诊断行：把「布局口径」和「渲染口径」的所有量摆在同一行，
        /// 用来判定把手横跳的 60px 到底来自"布局量到旧偏移""PointToScreen 失真"
        /// 还是"补偿作用在了别的元素上（缩放/通道变换没算进去）"。
        /// 只在单帧补偿量变化 &gt;3px 时打一行。
        /// </summary>
        private void TraceFloatingBarFlipProbe(string tag, double shiftTarget)
        {
            try
            {
                bool vertical = IsVerticalToolbar;
                double scale = vertical ? GetFloatingBarScaleY() : GetFloatingBarScaleX();

                string arranged = "?";
                if (TryGetFloatingBarArrangedHeadOffset(out double arrangedHeadOffset))
                    arranged = arrangedHeadOffset.ToString("F1");

                string renderedLeft = "?";
                string renderedCenter = "?";
                if (TryGetFloatingBarRenderedHeadOffset(out double renderedHeadLeft, out double headHalf))
                {
                    renderedLeft = renderedHeadLeft.ToString("F1");
                    renderedCenter = (renderedHeadLeft + headHalf).ToString("F1");
                }

                double extentDesired = MeasureFloatingBarExtent(vertical);
                double extentActual = 0;
                string barTransform = "bar=?";
                string barMargin = "?";
                string barPx = "?";
                var viewbox = ViewboxFloatingBar;
                if (viewbox != null)
                {
                    extentActual = vertical ? viewbox.ActualHeight : viewbox.ActualWidth;
                    barMargin = $"({viewbox.Margin.Left:F1},{viewbox.Margin.Top:F1})";
                    barTransform = "lt=" + DescribeFloatingBarTransform(viewbox.LayoutTransform)
                        + " rt=" + DescribeFloatingBarTransform(viewbox.RenderTransform);
                    Point origin = viewbox.PointToScreen(new Point(0, 0));
                    barPx = $"({origin.X:F1},{origin.Y:F1})";
                }

                string headPx = "?";
                if (TryGetFloatingBarHeadScreenPoint(out Point point))
                    headPx = $"({point.X:F1},{point.Y:F1})";

                double m11 = double.NaN;
                var drag = FindDragHandleInRoot();
                if (drag != null && viewbox != null)
                {
                    try
                    {
                        var toBar = drag.TransformToAncestor(viewbox);
                        m11 = toBar.Transform(new Point(1, 0)).X - toBar.Transform(new Point(0, 0)).X;
                    }
                    catch
                    {
                        m11 = double.NaN;
                    }
                }

                // 抓手自己的口径：Margin / 布局槽 / RenderTransform。
                // "抓手被搬走"只有三种可能——布局把它排到别处、通道位移落在它身上、
                // 或者别处又在换它的 Margin；三项摆出来能一次判死。
                string dragTransform = "?";
                string dragMargin = "?";
                string dragSlot = "?";
                if (drag != null)
                {
                    dragTransform = DescribeFloatingBarTransform(drag.RenderTransform);
                    dragMargin = $"({drag.Margin.Left:F1},{drag.Margin.Top:F1},{drag.Margin.Right:F1},{drag.Margin.Bottom:F1})";
                    var dragRect = System.Windows.Controls.Primitives.LayoutInformation.GetLayoutSlot(drag);
                    dragSlot = $"({dragRect.X:F1},{dragRect.Y:F1},{dragRect.Width:F1},{dragRect.Height:F1})";
                }

                var spring = CurrentFloatingBarSpringOffset;
                var margin = FloatingBarTargetMargin;

                FloatingBarTrace(
                    $"flip-probe tag={tag} shiftTarget={shiftTarget:F2} applied={_floatingBarCenterFollowAppliedShift:F2} "
                    + $"scale={scale:F3} m11={m11:F3} spring=({spring.X:F1},{spring.Y:F1}) "
                    + $"arranged={arranged} renderedLeft={renderedLeft} renderedCenter={renderedCenter} "
                    + $"extentDesired={extentDesired:F1} extentActual={extentActual:F1} "
                    + $"margin=({margin.Left:F1},{margin.Top:F1}) barMargin={barMargin} "
                    + $"headPx={headPx} barPx={barPx} {barTransform} "
                    + $"dragMargin={dragMargin} dragSlot={dragSlot} dragRT={dragTransform} "
                    + "gridRT=" + DescribeFloatingBarTransform(GridFloatingBarContainer?.RenderTransform)
                    + " panelRT=" + DescribeFloatingBarTransform(StackPanelFloatingBarRoot?.RenderTransform)
                    + " " + FloatingBarGeoSnapshot());
            }
            catch (Exception ex)
            {
                FloatingBarTrace("flip-probe-failed " + ex.Message);
            }
        }

        /// <summary>取把手中心的屏幕物理像素（真实渲染位置，含缩放与所有 RenderTransform）。</summary>
        private bool TryGetFloatingBarHeadScreenPoint(out Point point)
        {
            point = default;

            var drag = FindDragHandleInRoot();
            if (drag == null) return false;
            if (!(drag.ActualWidth > 0.5) || !(drag.ActualHeight > 0.5)) return false;

            try
            {
                point = drag.PointToScreen(new Point(drag.ActualWidth / 2.0, drag.ActualHeight / 2.0));
                return double.IsFinite(point.X) && double.IsFinite(point.Y);
            }
            catch
            {
                return false;
            }
        }
    }
}
