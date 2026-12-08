using System;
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
        private static readonly Brush LabelForeground = Brushes.White;
        private static readonly Brush LabelBackground = new SolidColorBrush(Color.FromArgb(180, 0, 0, 0));

        private bool _debugPenActive;
        private double _debugPenTiltX;
        private double _debugPenTiltY;
        private double _debugPenPressure;
        private long _debugPenLastTick;

        /// <summary>笔事件入口：记录倾角/压感；触摸提升出来的伪笔事件忽略。</summary>
        internal void NoteDebugStylus(StylusEventArgs e)
        {
            try
            {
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

            foreach (var pair in _rawContacts)
            {
                var state = pair.Value;
                if (state.SuppressedByUi) continue;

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

                string sizeText = $"{state.LastW:F2}×{state.LastH:F2} DIP (raw {state.LastRawW}×{state.LastRawH})";
                string overrideText = RawSizeOverride.Enabled ? "  OVR" : string.Empty;
                var label = new TextBlock
                {
                    Text = $"#{pair.Key}  {sizeText}  P={state.LastPressure:F2}{overrideText}",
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
