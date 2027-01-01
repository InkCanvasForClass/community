using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using WpfCanvas = System.Windows.Controls.Canvas;
using System.Windows.Input;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Shapes;
using Ink_Canvas.UInk;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 参数化几何构图窗口。关键点始终保留为构造参数，拖动时重建预览，提交时形成一个 UInk 对象组。
    /// </summary>
    internal sealed class GeometryConstructionWindow : Window
    {
        private const double ViewWidth = 960;
        private const double ViewHeight = 540;
        private const double HandleRadius = 9;

        private sealed class ConstructionHandle
        {
            internal ConstructionHandle(string name, Point position)
            {
                Name = name;
                Position = position;
            }

            internal string Name { get; }
            internal Point Position { get; set; }
        }

        private readonly DrawingAttributes _drawingAttributes;
        private readonly double _targetWidth;
        private readonly double _targetHeight;
        private readonly Action<StrokeCollection> _apply;
        private readonly WpfCanvas _surface;
        private readonly ComboBox _toolPicker;
        private readonly ComboBox _sidePicker;
        private readonly CheckBox _ticksToggle;
        private readonly TextBlock _readout;
        private readonly List<ConstructionHandle> _handles = new List<ConstructionHandle>();
        private GeometryConstructionKind _kind;
        private int _draggingHandle = -1;

        internal GeometryConstructionWindow(DrawingAttributes drawingAttributes,
            double targetWidth, double targetHeight, Action<StrokeCollection> apply)
        {
            _drawingAttributes = drawingAttributes?.Clone() ?? new DrawingAttributes();
            _targetWidth = Math.Max(1, targetWidth);
            _targetHeight = Math.Max(1, targetHeight);
            _apply = apply ?? throw new ArgumentNullException(nameof(apply));

            Title = "参数化几何构图";
            Width = 1080;
            Height = 760;
            MinWidth = 900;
            MinHeight = 640;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            ResizeMode = ResizeMode.CanResizeWithGrip;
            Background = new SolidColorBrush(Color.FromRgb(243, 245, 248));
            FontFamily = new FontFamily("Segoe UI");

            var root = new Grid { Margin = new Thickness(16) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Content = root;

            var toolbar = new Grid { Margin = new Thickness(0, 0, 0, 12) };
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            toolbar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetRow(toolbar, 0);
            root.Children.Add(toolbar);

            toolbar.Children.Add(new TextBlock
            {
                Text = "构图类型",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0),
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(48, 54, 62))
            });
            _toolPicker = new ComboBox { Height = 34, MinWidth = 240, VerticalContentAlignment = VerticalAlignment.Center };
            AddTool("二维直角坐标系", GeometryConstructionKind.Coordinate2D);
            AddTool("三维坐标系", GeometryConstructionKind.Coordinate3D);
            AddTool("正弦函数图像", GeometryConstructionKind.Sine);
            AddTool("余弦函数图像", GeometryConstructionKind.Cosine);
            AddTool("正切函数图像", GeometryConstructionKind.Tangent);
            AddTool("椭圆（中心、长轴、焦点）", GeometryConstructionKind.Ellipse);
            AddTool("抛物线（顶点、焦点）", GeometryConstructionKind.Parabola);
            AddTool("双曲线（中心、顶点、共轭轴）", GeometryConstructionKind.Hyperbola);
            AddTool("圆柱", GeometryConstructionKind.Cylinder);
            AddTool("圆锥", GeometryConstructionKind.Cone);
            AddTool("圆台", GeometryConstructionKind.Frustum);
            AddTool("球体", GeometryConstructionKind.Sphere);
            AddTool("棱柱", GeometryConstructionKind.Prism);
            AddTool("棱锥", GeometryConstructionKind.Pyramid);
            AddTool("长方体", GeometryConstructionKind.Box);
            Grid.SetColumn(_toolPicker, 1);
            toolbar.Children.Add(_toolPicker);
            _toolPicker.SelectionChanged += ToolPicker_SelectionChanged;

            var sideLabel = new TextBlock
            {
                Text = "底面边数",
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(16, 0, 8, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(70, 76, 84))
            };
            Grid.SetColumn(sideLabel, 2);
            toolbar.Children.Add(sideLabel);
            _sidePicker = new ComboBox { Height = 34, Width = 78, SelectedIndex = 3, VerticalContentAlignment = VerticalAlignment.Center };
            foreach (int side in new[] { 3, 4, 5, 6, 8, 10, 12 })
                _sidePicker.Items.Add(side);
            _sidePicker.SelectedIndex = 3;
            Grid.SetColumn(_sidePicker, 3);
            toolbar.Children.Add(_sidePicker);
            _sidePicker.SelectionChanged += (s, e) => RenderPreview();

            _ticksToggle = new CheckBox
            {
                Content = "显示坐标刻度",
                IsChecked = true,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(18, 0, 0, 0)
            };
            Grid.SetColumn(_ticksToggle, 4);
            toolbar.Children.Add(_ticksToggle);
            _ticksToggle.Checked += (s, e) => RenderPreview();
            _ticksToggle.Unchecked += (s, e) => RenderPreview();

            var canvasBorder = new Border
            {
                Background = Brushes.White,
                BorderBrush = new SolidColorBrush(Color.FromRgb(208, 214, 222)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(8),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(canvasBorder, 1);
            root.Children.Add(canvasBorder);

            _surface = new WpfCanvas
            {
                Width = ViewWidth,
                Height = ViewHeight,
                Background = Brushes.White,
                ClipToBounds = true,
                Focusable = true
            };
            _surface.MouseMove += Surface_MouseMove;
            _surface.MouseLeftButtonUp += Surface_MouseLeftButtonUp;
            canvasBorder.Child = _surface;

            var footer = new Grid { Margin = new Thickness(0, 12, 0, 0) };
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            var infoPanel = new StackPanel { Orientation = Orientation.Vertical, VerticalAlignment = VerticalAlignment.Center };
            _readout = new TextBlock
            {
                Foreground = new SolidColorBrush(Color.FromRgb(61, 69, 79)),
                FontSize = 13,
                Text = "拖动画布中的控制点调整几何；按住 Shift 可按 15° 角度吸附。"
            };
            infoPanel.Children.Add(_readout);
            var hint = new TextBlock
            {
                Text = "蓝色：基准点　绿色：方向/尺寸　橙色：焦点或辅助点",
                Foreground = new SolidColorBrush(Color.FromRgb(112, 119, 128)),
                FontSize = 12,
                Margin = new Thickness(0, 4, 0, 0)
            };
            infoPanel.Children.Add(hint);
            Grid.SetColumn(infoPanel, 0);
            footer.Children.Add(infoPanel);

            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var resetButton = new Button { Content = "重置关键点", MinWidth = 100, Height = 36, Margin = new Thickness(0, 0, 8, 0) };
            resetButton.Click += (s, e) => ResetHandles();
            actions.Children.Add(resetButton);
            var cancelButton = new Button { Content = "取消", MinWidth = 82, Height = 36, Margin = new Thickness(0, 0, 8, 0) };
            cancelButton.Click += (s, e) => Close();
            actions.Children.Add(cancelButton);
            var applyButton = new Button { Content = "添加到画布", MinWidth = 120, Height = 36, IsDefault = true };
            applyButton.Click += ApplyButton_Click;
            actions.Children.Add(applyButton);
            Grid.SetColumn(actions, 1);
            footer.Children.Add(actions);

            _toolPicker.SelectedIndex = 0;
            ResetHandles();
        }

        private void AddTool(string label, GeometryConstructionKind kind)
        {
            _toolPicker.Items.Add(new ComboBoxItem { Content = label, Tag = kind });
        }

        private void ToolPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_toolPicker.SelectedItem is ComboBoxItem item && item.Tag is GeometryConstructionKind kind)
            {
                _kind = kind;
                ResetHandles();
            }
        }

        private void ResetHandles()
        {
            _handles.Clear();
            Point center = new Point(ViewWidth / 2, ViewHeight / 2);
            switch (_kind)
            {
                case GeometryConstructionKind.Coordinate2D:
                    AddHandle("原点", center);
                    AddHandle("X 轴端点", new Point(center.X + 245, center.Y));
                    AddHandle("Y 轴端点", new Point(center.X, center.Y - 205));
                    break;
                case GeometryConstructionKind.Coordinate3D:
                    AddHandle("原点", new Point(center.X, center.Y + 28));
                    AddHandle("X 轴端点", new Point(center.X + 205, center.Y + 142));
                    AddHandle("Y 轴端点", new Point(center.X - 205, center.Y + 142));
                    AddHandle("Z 轴端点", new Point(center.X, center.Y - 210));
                    break;
                case GeometryConstructionKind.Sine:
                case GeometryConstructionKind.Cosine:
                case GeometryConstructionKind.Tangent:
                    AddHandle("原点", center);
                    AddHandle("X 范围端点", new Point(center.X + 230, center.Y));
                    AddHandle("振幅端点", new Point(center.X, center.Y - 88));
                    break;
                case GeometryConstructionKind.Ellipse:
                    AddHandle("中心", center);
                    AddHandle("长轴端点", new Point(center.X + 190, center.Y));
                    AddHandle("焦点", new Point(center.X + 75, center.Y));
                    break;
                case GeometryConstructionKind.Parabola:
                    AddHandle("顶点", center);
                    AddHandle("焦点", new Point(center.X, center.Y - 78));
                    break;
                case GeometryConstructionKind.Hyperbola:
                    AddHandle("中心", center);
                    AddHandle("顶点", new Point(center.X + 85, center.Y));
                    AddHandle("共轭轴端点", new Point(center.X, center.Y - 70));
                    break;
                case GeometryConstructionKind.Cylinder:
                    AddHandle("底面中心", new Point(center.X, center.Y + 125));
                    AddHandle("底面半径", new Point(center.X + 115, center.Y + 125));
                    AddHandle("顶面中心", new Point(center.X, center.Y - 155));
                    break;
                case GeometryConstructionKind.Cone:
                    AddHandle("底面中心", new Point(center.X, center.Y + 135));
                    AddHandle("底面半径", new Point(center.X + 120, center.Y + 135));
                    AddHandle("顶点", new Point(center.X, center.Y - 175));
                    break;
                case GeometryConstructionKind.Frustum:
                    AddHandle("下底面中心", new Point(center.X, center.Y + 135));
                    AddHandle("下底面半径", new Point(center.X + 120, center.Y + 135));
                    AddHandle("上底面中心", new Point(center.X, center.Y - 150));
                    AddHandle("上底面半径", new Point(center.X + 60, center.Y - 150));
                    break;
                case GeometryConstructionKind.Sphere:
                    AddHandle("球心", center);
                    AddHandle("半径端点", new Point(center.X + 145, center.Y));
                    break;
                case GeometryConstructionKind.Prism:
                    AddHandle("底面中心", new Point(center.X, center.Y + 125));
                    AddHandle("底面顶点", new Point(center.X + 120, center.Y + 125));
                    AddHandle("顶面中心", new Point(center.X, center.Y - 145));
                    break;
                case GeometryConstructionKind.Pyramid:
                    AddHandle("底面中心", new Point(center.X, center.Y + 130));
                    AddHandle("底面顶点", new Point(center.X + 120, center.Y + 130));
                    AddHandle("棱锥顶点", new Point(center.X, center.Y - 165));
                    break;
                case GeometryConstructionKind.Box:
                    AddHandle("基准角点", new Point(center.X - 100, center.Y + 90));
                    AddHandle("宽度端点", new Point(center.X + 105, center.Y + 90));
                    AddHandle("高度端点", new Point(center.X - 100, center.Y - 125));
                    AddHandle("深度端点", new Point(center.X + 5, center.Y - 20));
                    break;
            }

            RenderPreview();
        }

        private void AddHandle(string name, Point point) => _handles.Add(new ConstructionHandle(name, point));

        private void RenderPreview()
        {
            if (_surface == null) return;
            _surface.Children.Clear();
            DrawGrid();

            int sides = _sidePicker?.SelectedItem is int selected ? selected : 6;
            bool showTicks = _ticksToggle?.IsChecked ?? true;
            var points = _handles.Select(handle => handle.Position).ToArray();
            var paths = GeometryConstructionModel.Build(_kind, points, sides, showTicks);
            foreach (var path in paths)
            {
                if (path.Points.Count < 2) continue;
                var polyline = new Polyline
                {
                    Points = new PointCollection(path.Points),
                    Stroke = new SolidColorBrush(Color.FromRgb(54, 89, 128)),
                    StrokeThickness = 2.0,
                    StrokeLineJoin = PenLineJoin.Round,
                    StrokeStartLineCap = PenLineCap.Round,
                    StrokeEndLineCap = PenLineCap.Round
                };
                if (path.Dashed) polyline.StrokeDashArray = new DoubleCollection { 4, 3 };
                _surface.Children.Add(polyline);
            }

            for (int i = 0; i < _handles.Count; i++)
            {
                var handle = _handles[i];
                Brush fill = i == 0
                    ? new SolidColorBrush(Color.FromRgb(41, 111, 190))
                    : i == 1
                        ? new SolidColorBrush(Color.FromRgb(38, 151, 112))
                        : new SolidColorBrush(Color.FromRgb(224, 135, 43));
                var marker = new Ellipse
                {
                    Width = HandleRadius * 2,
                    Height = HandleRadius * 2,
                    Fill = fill,
                    Stroke = Brushes.White,
                    StrokeThickness = 2,
                    Cursor = Cursors.SizeAll,
                    ToolTip = handle.Name,
                    Tag = i
                };
                WpfCanvas.SetLeft(marker, handle.Position.X - HandleRadius);
                WpfCanvas.SetTop(marker, handle.Position.Y - HandleRadius);
                marker.MouseLeftButtonDown += Handle_MouseLeftButtonDown;
                _surface.Children.Add(marker);

                var label = new TextBlock
                {
                    Text = handle.Name,
                    FontSize = 12,
                    Foreground = new SolidColorBrush(Color.FromRgb(54, 60, 68)),
                    Background = new SolidColorBrush(Color.FromArgb(210, 255, 255, 255)),
                    IsHitTestVisible = false
                };
                WpfCanvas.SetLeft(label, handle.Position.X + 12);
                WpfCanvas.SetTop(label, handle.Position.Y + 6);
                _surface.Children.Add(label);
            }

            UpdateReadout();
        }

        private void DrawGrid()
        {
            for (double x = 0; x <= ViewWidth; x += 40)
            {
                var line = new System.Windows.Shapes.Line
                {
                    X1 = x,
                    X2 = x,
                    Y1 = 0,
                    Y2 = ViewHeight,
                    Stroke = new SolidColorBrush(Color.FromRgb(239, 242, 246)),
                    StrokeThickness = x == ViewWidth / 2 ? 1.2 : 0.6,
                    IsHitTestVisible = false
                };
                _surface.Children.Add(line);
            }

            for (double y = 0; y <= ViewHeight; y += 40)
            {
                var line = new System.Windows.Shapes.Line
                {
                    X1 = 0,
                    X2 = ViewWidth,
                    Y1 = y,
                    Y2 = y,
                    Stroke = new SolidColorBrush(Color.FromRgb(239, 242, 246)),
                    StrokeThickness = y == ViewHeight / 2 ? 1.2 : 0.6,
                    IsHitTestVisible = false
                };
                _surface.Children.Add(line);
            }
        }

        private void Handle_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.Tag is int index)
            {
                _draggingHandle = index;
                _surface.CaptureMouse();
                e.Handled = true;
            }
        }

        private void Surface_MouseMove(object sender, MouseEventArgs e)
        {
            if (_draggingHandle < 0 || _draggingHandle >= _handles.Count || e.LeftButton != MouseButtonState.Pressed)
                return;

            Point point = e.GetPosition(_surface);
            point.X = Math.Max(12, Math.Min(ViewWidth - 12, point.X));
            point.Y = Math.Max(12, Math.Min(ViewHeight - 12, point.Y));

            if (_draggingHandle > 0 && Keyboard.Modifiers.HasFlag(ModifierKeys.Shift))
                point = SnapFromOrigin(_handles[0].Position, point);

            Point previous = _handles[_draggingHandle].Position;
            if (_draggingHandle == 0)
            {
                // Moving the base handle translates the whole construction instead of deforming it.
                Vector offset = point - previous;
                foreach (var handle in _handles)
                    handle.Position += offset;
            }
            else
            {
                _handles[_draggingHandle].Position = point;
                ConstrainDependentHandles();
            }

            RenderPreview();
        }

        private void ConstrainDependentHandles()
        {
            if (_handles.Count < 3 ||
                (_kind != GeometryConstructionKind.Ellipse && _kind != GeometryConstructionKind.Hyperbola))
                return;

            Point center = _handles[0].Position;
            Vector major = _handles[1].Position - center;
            double length = major.Length;
            if (length < 0.001) return;

            Vector axis = major / length;
            Vector dependentAxis = _kind == GeometryConstructionKind.Ellipse
                ? axis
                : new Vector(-axis.Y, axis.X);
            double projection = Vector.Multiply(_handles[2].Position - center, dependentAxis);

            if (_kind == GeometryConstructionKind.Ellipse)
                projection = Math.Max(-length * 0.97, Math.Min(length * 0.97, projection));

            _handles[2].Position = center + dependentAxis * projection;
        }

        private static Point SnapFromOrigin(Point origin, Point point)
        {
            Vector delta = point - origin;
            if (delta.Length < 1) return point;
            double angle = Math.Atan2(delta.Y, delta.X);
            double step = Math.PI / 12;
            double snapped = Math.Round(angle / step) * step;
            return origin + new Vector(Math.Cos(snapped), Math.Sin(snapped)) * delta.Length;
        }

        private void Surface_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (_draggingHandle < 0) return;
            _draggingHandle = -1;
            _surface.ReleaseMouseCapture();
            e.Handled = true;
        }

        private void UpdateReadout()
        {
            if (_readout == null || _handles.Count == 0) return;
            var values = new List<string>();
            foreach (var handle in _handles)
                values.Add(handle.Name + $" ({handle.Position.X:0}, {handle.Position.Y:0})");

            if (_kind == GeometryConstructionKind.Ellipse && _handles.Count >= 3)
            {
                double a = (_handles[1].Position - _handles[0].Position).Length;
                double c = Math.Min(a * 0.97, Math.Abs(Vector.Multiply(_handles[2].Position - _handles[0].Position,
                    (_handles[1].Position - _handles[0].Position).Length > 0
                        ? (_handles[1].Position - _handles[0].Position) / a : new Vector(1, 0))));
                double b = Math.Sqrt(Math.Max(0, a * a - c * c));
                values.Add($"半长轴 {a:0.0} · 半短轴 {b:0.0} · 焦距 {c:0.0}");
            }
            else if (_kind == GeometryConstructionKind.Parabola && _handles.Count >= 2)
                values.Add($"焦距 {(_handles[1].Position - _handles[0].Position).Length:0.0}");
            else if (_kind == GeometryConstructionKind.Hyperbola && _handles.Count >= 3)
                values.Add($"a {(_handles[1].Position - _handles[0].Position).Length:0.0} · b {(_handles[2].Position - _handles[0].Position).Length:0.0}");

            _readout.Text = string.Join("    ", values);
        }

        private void ApplyButton_Click(object sender, RoutedEventArgs e)
        {
            int sides = _sidePicker.SelectedItem is int selected ? selected : 6;
            var paths = GeometryConstructionModel.Build(_kind,
                _handles.Select(handle => handle.Position).ToArray(), sides, _ticksToggle.IsChecked == true);
            var strokes = BuildStrokes(paths);
            if (strokes.Count == 0)
            {
                _readout.Text = "当前控制点不足以构成有效图形，请调整后重试。";
                return;
            }

            _apply(strokes);
            DialogResult = true;
        }

        private StrokeCollection BuildStrokes(List<GeometryConstructionPath> paths)
        {
            var strokes = new StrokeCollection();
            double scale = Math.Min(1.0, Math.Min(_targetWidth / ViewWidth, _targetHeight / ViewHeight) * 0.82);
            if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0) scale = 1;
            Point boardCenter = new Point(_targetWidth / 2, _targetHeight / 2);
            Point viewCenter = new Point(ViewWidth / 2, ViewHeight / 2);

            foreach (var path in paths)
            {
                IEnumerable<List<Point>> pieces = path.Dashed ? CreateDashPieces(path.Points) : new[] { path.Points };
                foreach (var piece in pieces)
                {
                    if (piece.Count < 2) continue;
                    var stylusPoints = new StylusPointCollection();
                    foreach (Point source in piece)
                    {
                        Point mapped = boardCenter + (source - viewCenter) * scale;
                        stylusPoints.Add(new StylusPoint(mapped.X, mapped.Y, 0.5f));
                    }

                    var attributes = _drawingAttributes.Clone();
                    attributes.FitToCurve = false;
                    strokes.Add(new Stroke(stylusPoints, attributes));
                }
            }
            return strokes;
        }

        private static List<List<Point>> CreateDashPieces(IReadOnlyList<Point> points)
        {
            const double dashLength = 8;
            const double gapLength = 5;
            var result = new List<List<Point>>();
            bool drawing = true;
            double remaining = dashLength;
            for (int i = 1; i < points.Count; i++)
            {
                Point start = points[i - 1];
                Vector segment = points[i] - start;
                double length = segment.Length;
                if (length < 0.001) continue;
                Vector direction = segment / length;
                double offset = 0;
                while (offset < length - 0.001)
                {
                    double amount = Math.Min(remaining, length - offset);
                    if (drawing && amount > 0.001)
                        result.Add(new List<Point> { start + direction * offset, start + direction * (offset + amount) });
                    offset += amount;
                    remaining -= amount;
                    if (remaining <= 0.001)
                    {
                        drawing = !drawing;
                        remaining = drawing ? dashLength : gapLength;
                    }
                }
            }
            return result;
        }
    }
}
