using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using Ink_Canvas.Ink;

namespace Ink_Canvas
{
    /// <summary>
    /// 输入调试框：在画布最上层实时画出每个 raw 触点的接触框与尺寸/压感，
    /// 以及最近一次笔的倾角与压感。只在“输入调试”开启时显示。
    /// </summary>
    public partial class MainWindow
    {
        private static readonly Brush TouchStroke = new SolidColorBrush(Color.FromRgb(0x2A, 0xA9, 0xFF));
        private static readonly Brush TouchFill = new SolidColorBrush(Color.FromArgb(28, 0x2A, 0xA9, 0xFF));
        private static readonly Brush PalmStroke = new SolidColorBrush(Color.FromRgb(0xFF, 0x4D, 0x4F));
        private static readonly Brush PalmFill = new SolidColorBrush(Color.FromArgb(32, 0xFF, 0x4D, 0x4F));
        // 校准后擦除区：与 TouchSuite 预览一致的绿色框（描边 Lime + 20% 填充）。
        private static readonly Brush CalibratedStroke = Brushes.Lime;
        private static readonly Brush CalibratedFill = new SolidColorBrush(Color.FromArgb(0x33, 0x00, 0xFF, 0x00));
        private static readonly Brush LabelForeground = Brushes.White;
        private static readonly Brush LabelBackground = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0));

        private bool _debugPenActive;
        private double _debugPenTiltX;
        private double _debugPenTiltY;
        private double _debugPenPressure;
        private long _debugPenLastTick;

        /// <summary>WPF 触摸栈上报的接触尺寸（DIP），按 TouchDevice.Id 记录，供调试框与 raw 尺寸并列显示。</summary>
        private sealed class WpfTouchDebugState
        {
            public double X;
            public double Y;
            public double W;
            public double H;
            public long Tick;
        }

        private readonly Dictionary<int, WpfTouchDebugState> _wpfDebugTouches = new Dictionary<int, WpfTouchDebugState>();
        private readonly List<int> _wpfDebugPruneBuffer = new List<int>();
        private readonly HashSet<int> _wpfDebugMatched = new HashSet<int>();

        // raw 模式下触摸在 PreviewStylus 阶段就被截断，WPF 不会再提升出 Touch 事件，
        // 所以另存一份来自触摸笔 StylusPoint 的数据作为 WPF 侧尺寸来源。
        private readonly Dictionary<int, WpfTouchDebugState> _wpfStylusDebugTouches = new Dictionary<int, WpfTouchDebugState>();
        private readonly List<int> _wpfStylusDebugPruneBuffer = new List<int>();
        private readonly HashSet<int> _wpfStylusDebugMatched = new HashSet<int>();

        // 校准后擦除区调试框：每个 raw 触点复用运行时同一套手掌擦算法（含校准、阈值、压感、倍率）。
        private readonly Dictionary<int, PalmEraserContactTracker> _debugPalmTrackers = new Dictionary<int, PalmEraserContactTracker>();
        private readonly Dictionary<int, double> _debugPalmLockedAreas = new Dictionary<int, double>();
        private readonly List<int> _debugPalmPruneBuffer = new List<int>();

        /// <summary>按运行时手掌擦逻辑计算该触点的擦除区尺寸；未达到手掌阈值时返回 false（维持书写）。</summary>
        private bool TryGetDebugCalibratedSize(int id, RawContactState state, out double width, out double height)
        {
            width = height = 0;
            if (!(state.LastW > 0) || !(state.LastH > 0)) return false;
            if (!_debugPalmTrackers.TryGetValue(id, out var tracker))
            {
                tracker = new PalmEraserContactTracker();
                _debugPalmTrackers[id] = tracker;
            }
            double locked = _debugPalmLockedAreas.TryGetValue(id, out double value) ? value : 0;
            if (!UpdatePalmContact(tracker, state.LastW, state.LastH, state.LastPressure,
                    ref locked, out width, out height, "Raw"))
                return false;
            _debugPalmLockedAreas[id] = locked;
            return true;
        }

        /// <summary>
        /// WPF 触摸入口（raw 触摸路由里调用）：记录 TouchPoint 的接触框尺寸/压感。
        /// 即使该触摸已被 raw 接管、WPF 不再出墨，事件本身仍带尺寸，可用来对照两套输入栈。
        /// </summary>
        internal void NoteWpfTouchDebug(TouchEventArgs e, bool up = false)
        {
            try
            {
                if (Settings?.Input?.ShowInputDebug != true) return;
                int id = e.TouchDevice.Id;
                if (up)
                {
                    _wpfDebugTouches.Remove(id);
                    return;
                }
                var point = e.GetTouchPoint(this);
                if (!_wpfDebugTouches.TryGetValue(id, out var state))
                {
                    state = new WpfTouchDebugState();
                    _wpfDebugTouches[id] = state;
                }
                state.X = point.Position.X;
                state.Y = point.Position.Y;
                state.W = point.Size.Width;
                state.H = point.Size.Height;
                state.Tick = Environment.TickCount64;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        /// <summary>
        /// WPF 触摸笔入口（PreviewStylusDown/Move 里调用）：raw 模式把触摸笔标成 Handled 后，
        /// WPF 就不再提升 Touch 事件，TouchDown 那条路永远录不到数据；
        /// 这里直接从 StylusPoint 取位置与接触尺寸，作为 WPF 侧尺寸的对照来源。
        /// </summary>
        internal void NoteWpfStylusDebug(StylusEventArgs e, bool up = false)
        {
            try
            {
                if (Settings?.Input?.ShowInputDebug != true) return;
                var device = e.StylusDevice;
                if (device == null) return;
                int id = device.Id;
                if (up)
                {
                    _wpfStylusDebugTouches.Remove(id);
                    return;
                }
                var points = e.GetStylusPoints(this);
                if (points == null || points.Count == 0) return;
                var point = points[points.Count - 1];
                var position = point.ToPoint();
                // 接触宽高是标准笔属性，设备没上报时属性集里没有，取 0。
                double w = 0, h = 0;
                if (point.HasProperty(StylusPointProperties.Width))
                    w = point.GetPropertyValue(StylusPointProperties.Width);
                if (point.HasProperty(StylusPointProperties.Height))
                    h = point.GetPropertyValue(StylusPointProperties.Height);
                if (!_wpfStylusDebugTouches.TryGetValue(id, out var state))
                {
                    state = new WpfTouchDebugState();
                    _wpfStylusDebugTouches[id] = state;
                }
                state.X = position.X;
                state.Y = position.Y;
                state.W = w;
                state.H = h;
                state.Tick = Environment.TickCount64;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        /// <summary>按坐标就近匹配一个尚未被占用的 WPF 触摸（两套栈的触点 id 不同，只能靠位置配对）。</summary>
        private WpfTouchDebugState FindWpfTouchNear(double x, double y, out int id)
        {
            var touch = FindWpfTouchNear(_wpfDebugTouches, _wpfDebugMatched, x, y, out id);
            if (touch != null) return touch;
            return FindWpfTouchNear(_wpfStylusDebugTouches, _wpfStylusDebugMatched, x, y, out id);
        }

        private static WpfTouchDebugState FindWpfTouchNear(
            Dictionary<int, WpfTouchDebugState> source, HashSet<int> matched, double x, double y, out int id)
        {
            id = -1;
            WpfTouchDebugState best = null;
            double bestDistance = 120 * 120;
            foreach (var pair in source)
            {
                if (matched.Contains(pair.Key)) continue;
                double dx = pair.Value.X - x;
                double dy = pair.Value.Y - y;
                double distance = dx * dx + dy * dy;
                if (distance >= bestDistance) continue;
                bestDistance = distance;
                best = pair.Value;
                id = pair.Key;
            }
            return best;
        }

        /// <summary>笔事件入口：记录倾角/压感；触摸提升出来的伪笔事件忽略。</summary>
        internal void NoteDebugStylus(StylusEventArgs e)
        {
            try
            {
                if (Settings?.Input?.ShowInputDebug != true) return;
                var tabletType = e.StylusDevice?.TabletDevice?.Type;
                if (tabletType != TabletDeviceType.Stylus) return;

                var points = e.GetStylusPoints(this);
                if (points == null || points.Count == 0) return;
                var point = points[points.Count - 1];

                _debugPenTiltX = point.GetPropertyValue(StylusPointProperties.XTiltOrientation);
                _debugPenTiltY = point.GetPropertyValue(StylusPointProperties.YTiltOrientation);
                _debugPenPressure = point.PressureFactor;
                _debugPenLastTick = Environment.TickCount64;
                _debugPenActive = true;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        /// <summary>每批输入后刷新调试框；关闭调试或无触点时隐藏。</summary>
        internal void UpdateTouchDebugOverlay()
        {
            var layer = TouchDebugOverlayLayer;
            if (layer == null) return;

            if (Settings?.Input?.ShowInputDebug != true)
            {
                if (layer.Children.Count > 0) layer.Children.Clear();
                layer.Visibility = Visibility.Collapsed;
                return;
            }

            layer.Children.Clear();
            bool any = false;

            // 清掉已抬手的 WPF 触点（丢 Up 时靠超时兜底），避免配对到过期尺寸。
            long now = Environment.TickCount64;
            if (_wpfDebugTouches.Count > 0)
            {
                _wpfDebugPruneBuffer.Clear();
                foreach (var pair in _wpfDebugTouches)
                    if (now - pair.Value.Tick > 500) _wpfDebugPruneBuffer.Add(pair.Key);
                foreach (var id in _wpfDebugPruneBuffer) _wpfDebugTouches.Remove(id);
            }
            _wpfDebugMatched.Clear();
            if (_wpfStylusDebugTouches.Count > 0)
            {
                _wpfStylusDebugPruneBuffer.Clear();
                foreach (var pair in _wpfStylusDebugTouches)
                    if (now - pair.Value.Tick > 500) _wpfStylusDebugPruneBuffer.Add(pair.Key);
                foreach (var id in _wpfStylusDebugPruneBuffer) _wpfStylusDebugTouches.Remove(id);
            }
            _wpfStylusDebugMatched.Clear();

            // 移除已抬手的触点对应的校准调试状态，避免 id 复用后串数据。
            if (_debugPalmTrackers.Count > 0)
            {
                _debugPalmPruneBuffer.Clear();
                foreach (var id in _debugPalmTrackers.Keys)
                    if (!_rawContacts.ContainsKey(id)) _debugPalmPruneBuffer.Add(id);
                foreach (var id in _debugPalmPruneBuffer)
                {
                    _debugPalmTrackers.Remove(id);
                    _debugPalmLockedAreas.Remove(id);
                }
            }

            foreach (var pair in _rawContacts)
            {
                var state = pair.Value;
                // 手写笔由独立的 WPF 笔调试行显示倾角/压感；这里只画触摸接触框。
                if (state.SuppressedByUi || state.IsPen) continue;

                any = true;
                double width = Math.Max(state.LastW, 2);
                double height = Math.Max(state.LastH, 2);
                bool palm = state.Palm || _rawPalmActive;
                var rect = new Rectangle
                {
                    Width = width,
                    Height = height,
                    Stroke = palm ? PalmStroke : TouchStroke,
                    Fill = palm ? PalmFill : TouchFill,
                    StrokeThickness = 1.5,
                    IsHitTestVisible = false
                };
                System.Windows.Controls.Canvas.SetLeft(rect, state.LastX - width / 2);
                System.Windows.Controls.Canvas.SetTop(rect, state.LastY - height / 2);
                layer.Children.Add(rect);

                // 校准后擦除区绿框：尺寸与运行时手掌擦完全一致（按 raw 来源解析校准数据）。
                bool hasCalibrated = TryGetDebugCalibratedSize(pair.Key, state, out double calibratedW, out double calibratedH);
                if (hasCalibrated)
                {
                    Shape calibrated = isEraserCircleShape
                        ? new Ellipse { Width = calibratedW, Height = calibratedH }
                        : new Rectangle { Width = calibratedW, Height = calibratedH };
                    calibrated.Stroke = CalibratedStroke;
                    calibrated.Fill = CalibratedFill;
                    calibrated.StrokeThickness = 2;
                    calibrated.IsHitTestVisible = false;
                    System.Windows.Controls.Canvas.SetLeft(calibrated, state.LastX - calibratedW / 2);
                    System.Windows.Controls.Canvas.SetTop(calibrated, state.LastY - calibratedH / 2);
                    layer.Children.Add(calibrated);
                }

                var wpfTouch = FindWpfTouchNear(state.LastX, state.LastY, out int wpfId);
                if (wpfTouch != null) _wpfDebugMatched.Add(wpfId);
                string sizeText = $"Raw {state.LastW:F2}×{state.LastH:F2} DIP (raw {state.LastRawW}×{state.LastRawH})";
                string wpfText = wpfTouch != null
                    ? $"WPF {wpfTouch.W:F2}×{wpfTouch.H:F2}"
                    : "WPF -";
                string calibratedText = hasCalibrated
                    ? $"校准 {calibratedW:F1}×{calibratedH:F1}"
                    : "校准 -";
                string overrideText = RawSizeOverride.Enabled ? "  OVR" : string.Empty;
                var label = new TextBlock
                {
                    Text = $"#{pair.Key}  {sizeText}  {wpfText}  {calibratedText}  P={state.LastPressure:F2}{overrideText}",
                    FontSize = 11,
                    Foreground = LabelForeground,
                    Background = LabelBackground,
                    Padding = new Thickness(3, 1, 3, 1),
                    IsHitTestVisible = false
                };
                System.Windows.Controls.Canvas.SetLeft(label, state.LastX + width / 2 + 18);
                System.Windows.Controls.Canvas.SetTop(label, state.LastY - 24);
                layer.Children.Add(label);
            }

            if (_debugPenActive && Environment.TickCount64 - _debugPenLastTick <= 1200)
            {
                any = true;
                var penLabel = new TextBlock
                {
                    Text = $"笔  倾斜 X={_debugPenTiltX:F0}°  Y={_debugPenTiltY:F0}°  P={_debugPenPressure:F2}",
                    FontSize = 12,
                    Foreground = LabelForeground,
                    Background = LabelBackground,
                    Padding = new Thickness(4, 2, 4, 2),
                    IsHitTestVisible = false
                };
                System.Windows.Controls.Canvas.SetLeft(penLabel, 12);
                System.Windows.Controls.Canvas.SetTop(penLabel, 12);
                layer.Children.Add(penLabel);
            }

            layer.Visibility = any ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}
