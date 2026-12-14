using Ink_Canvas.Helpers.Motion;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ink_Canvas.Controls
{
    public partial class ToolbarImageButton : UserControl
    {
        private static ToolbarImageButton _lastPressedButton;
        private bool _isVerticalOrientation;
        private SpringTranslateAnimator _contentSpring;
        private int _selectionAnimationVersion;
        private int _backgroundAnimationVersion;

        /// <summary>内容层的弹簧驱动器：位移全部由它接管 ButtonContent 的 RenderTransform。</summary>
        private SpringTranslateAnimator ContentSpring =>
            _contentSpring ??= SpringTranslateAnimator.For(ButtonContent);

        public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(
            nameof(Label), typeof(string), typeof(ToolbarImageButton),
            new PropertyMetadata(string.Empty, (d, e) => ((ToolbarImageButton)d).LabelTextBlock.Text = (string)e.NewValue));

        public string Label
        {
            get => (string)GetValue(LabelProperty);
            set => SetValue(LabelProperty, value);
        }

        public static readonly DependencyProperty IconGeometryDrawingProperty = DependencyProperty.Register(
            nameof(IconGeometryDrawing), typeof(GeometryDrawing), typeof(ToolbarImageButton),
            new PropertyMetadata(null, OnIconGeometryDrawingChanged));

        private static void OnIconGeometryDrawingChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var button = (ToolbarImageButton)d;
            if (e.NewValue is GeometryDrawing newDrawing)
            {
                button.IconGeometryInternal.Geometry = newDrawing.Geometry;
                button.IconGeometryInternal.Brush = newDrawing.Brush;
            }
        }

        public GeometryDrawing IconGeometryDrawing
        {
            get => (GeometryDrawing)GetValue(IconGeometryDrawingProperty);
            set => SetValue(IconGeometryDrawingProperty, value);
        }

        public GeometryDrawing Icon => IconGeometryInternal;

        public GeometryDrawing Badge => BadgeGeometryInternal;

        public GeometryDrawing GeometryDrawing => IconGeometryInternal;

        public static readonly DependencyProperty IconBrushProperty = DependencyProperty.Register(
            nameof(IconBrush), typeof(Brush), typeof(ToolbarImageButton),
            new PropertyMetadata(null, (d, e) => ((ToolbarImageButton)d).IconGeometryInternal.Brush = (Brush)e.NewValue));

        public Brush IconBrush
        {
            get => (Brush)GetValue(IconBrushProperty);
            set => SetValue(IconBrushProperty, value);
        }

        private GeometryDrawing _iconInnerOutlineOverlay;

        /// <summary>
        /// 为图标添加向内描边：描边完全位于图标轮廓内部，不会改变图标的视觉大小。
        /// 实现方式为以 2 倍线宽居中描边，并将整层裁剪到图标轮廓内，外半圈被裁掉，只保留向内的半圈。
        /// </summary>
        /// <param name="outlineBrush">描边颜色</param>
        /// <param name="width">描边可见宽度（图标 24x24 坐标系单位）</param>
        public void SetIconInnerOutline(Brush outlineBrush, double width)
        {
            if (IconGeometryInternal == null || IconClipGroup == null) return;
            var geometry = IconGeometryInternal.Geometry;
            if (geometry == null) return;

            if (_iconInnerOutlineOverlay == null)
            {
                _iconInnerOutlineOverlay = new GeometryDrawing();
                IconClipGroup.Children.Add(_iconInnerOutlineOverlay);
            }

            IconClipGroup.ClipGeometry = geometry;
            _iconInnerOutlineOverlay.Geometry = geometry;
            _iconInnerOutlineOverlay.Brush = null;
            _iconInnerOutlineOverlay.Pen = new Pen(outlineBrush, width * 2)
            {
                StartLineCap = PenLineCap.Round,
                EndLineCap = PenLineCap.Round,
                LineJoin = PenLineJoin.Round
            };
        }

        /// <summary>
        /// 移除图标描边。
        /// </summary>
        public void ClearIconInnerOutline()
        {
            if (IconClipGroup == null) return;

            IconClipGroup.ClipGeometry = null;
            if (_iconInnerOutlineOverlay != null)
            {
                IconClipGroup.Children.Remove(_iconInnerOutlineOverlay);
                _iconInnerOutlineOverlay = null;
            }
        }

        public static readonly DependencyProperty LabelBrushProperty = DependencyProperty.Register(
            nameof(LabelBrush), typeof(Brush), typeof(ToolbarImageButton),
            new PropertyMetadata(null, (d, e) =>
            {
                var b = (ToolbarImageButton)d;
                if (e.NewValue is Brush brush) b.LabelTextBlock.Foreground = brush;
            }));

        public Brush LabelBrush
        {
            get => (Brush)GetValue(LabelBrushProperty);
            set => SetValue(LabelBrushProperty, value);
        }

        public new Brush Background
        {
            get => ButtonBorder.Background;
            set => ButtonBorder.Background = value;
        }

        public double LabelFontSize
        {
            get => LabelTextBlock.FontSize;
            set => LabelTextBlock.FontSize = value;
        }

        public TextBlock LabelTextBlockControl => LabelTextBlock;

        public Border SelectionBackgroundElement => SelectionBackground;

        public Border SelectionIndicatorElement => SelectionIndicator;

        public bool IsSelectionVisualAnimating { get; private set; }

        public double IconHeight
        {
            get => ButtonImage.Height;
            set => ButtonImage.Height = value;
        }

        public void ApplyOrientation(bool isVertical)
        {
            _isVerticalOrientation = isVertical;

            // 未选中态的内容偏移（横排下移 2px、竖排左移 2px）必须建控件时就落在位上。
            // 否则"从没选中过"的按钮停在 0 偏移，比"选中过又取消"的按钮高 2px，
            // 于是同一工具栏会出现三种高度：没选中过的 / 选中的 / 选中过但已取消的。
            ContentSpring.SetOffset(isVertical ? new Vector(-2, 0) : new Vector(0, 2));

            if (isVertical)
            {
                // 竖排滑槽实际就是 52x44（ButtonPanel 43x44 + 左右边距 2/7），
                // 写死在这里，首次测量不再等图标内容。
                Width = 52;
                Height = 44;
                ButtonPanel.Width = 43;
                ButtonPanel.Height = 44;
                ButtonBorder.Margin = new Thickness(2, 0, 7, 0);
                SelectionBackground.Width = 43;
                SelectionBackground.Height = 44;
                SelectionBackground.Margin = new Thickness(2, 0, 0, 0);
                SelectionIndicator.Width = 3;
                SelectionIndicator.Height = 16;
                SelectionIndicator.HorizontalAlignment = HorizontalAlignment.Right;
                SelectionIndicator.VerticalAlignment = VerticalAlignment.Center;
                SelectionIndicator.Margin = new Thickness(0, 0, 2, 0);
            }
            else
            {
                // 横排滑槽 44x52（ButtonPanel 44x43 + 上下边距 2/7）。
                Width = 44;
                Height = 52;
                ButtonPanel.Width = 44;
                ButtonPanel.Height = 43;
                ButtonBorder.Margin = new Thickness(0, 2, 0, 7);
                SelectionBackground.Width = 44;
                SelectionBackground.Height = 43;
                SelectionBackground.Margin = new Thickness(0, 2, 0, 0);
                SelectionIndicator.Width = 16;
                SelectionIndicator.Height = 3;
                SelectionIndicator.HorizontalAlignment = HorizontalAlignment.Center;
                SelectionIndicator.VerticalAlignment = VerticalAlignment.Bottom;
                SelectionIndicator.Margin = new Thickness(0, 0, 0, 2);
            }
        }

        public void ShowSelectionVisuals(
            Brush background,
            Brush indicator,
            bool animate,
            double durationSeconds,
            double initialAxisOffset = 0.0)
        {
            SelectionBackground.Background = background;
            SelectionIndicator.Background = indicator;
            SelectionBackground.Visibility = Visibility.Visible;
            SelectionIndicator.Visibility = Visibility.Visible;

            if (!animate || durationSeconds <= 0.001)
            {
                _selectionAnimationVersion++;
                _backgroundAnimationVersion++;
                IsSelectionVisualAnimating = false;
                SelectionBackground.BeginAnimation(OpacityProperty, null);
                SelectionBackground.Opacity = 1.0;
                SelectionBackground.RenderTransform = Transform.Identity;
                SelectionIndicator.BeginAnimation(OpacityProperty, null);
                SelectionIndicator.Opacity = 1.0;
                SelectionIndicator.RenderTransform = Transform.Identity;
                return;
            }

            BeginBackgroundAnimation(show: true, durationSeconds);
            BeginIndicatorAnimation(show: true, durationSeconds, initialAxisOffset);
        }

        public void HideSelectionVisuals(bool animate, double durationSeconds)
        {
            SelectionBackground.Visibility = Visibility.Hidden;

            if (!animate || durationSeconds <= 0.001 || !SelectionIndicator.IsVisible)
            {
                _selectionAnimationVersion++;
                _backgroundAnimationVersion++;
                IsSelectionVisualAnimating = false;
                SelectionBackground.BeginAnimation(OpacityProperty, null);
                SelectionBackground.Opacity = 1.0;
                SelectionBackground.RenderTransform = Transform.Identity;
                SelectionIndicator.BeginAnimation(OpacityProperty, null);
                SelectionIndicator.Visibility = Visibility.Hidden;
                SelectionIndicator.Opacity = 1.0;
                SelectionIndicator.RenderTransform = Transform.Identity;
                return;
            }

            BeginBackgroundAnimation(show: false, durationSeconds);
            BeginIndicatorAnimation(show: false, durationSeconds, 0.0);
        }

        private void BeginBackgroundAnimation(bool show, double durationSeconds)
        {
            int version = ++_backgroundAnimationVersion;
            SelectionBackground.BeginAnimation(OpacityProperty, null);
            SelectionBackground.RenderTransform = new ScaleTransform(
                show ? 0.9 : 1.0,
                show ? 0.9 : 1.0);
            SelectionBackground.RenderTransformOrigin = new Point(0.5, 0.5);
            SelectionBackground.Opacity = show ? 0.0 : 1.0;

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = new Duration(TimeSpan.FromSeconds(durationSeconds));
            var opacity = new DoubleAnimation(show ? 1.0 : 0.0, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            };
            opacity.Completed += (_, _) =>
            {
                if (version != _backgroundAnimationVersion) return;
                SelectionBackground.BeginAnimation(OpacityProperty, null);
                SelectionBackground.Opacity = show ? 1.0 : 0.0;
                if (show)
                {
                    SelectionBackground.RenderTransform = Transform.Identity;
                }
                else
                {
                    SelectionBackground.Visibility = Visibility.Hidden;
                    SelectionBackground.Opacity = 1.0;
                    SelectionBackground.RenderTransform = Transform.Identity;
                }
            };
            SelectionBackground.BeginAnimation(
                OpacityProperty,
                opacity,
                HandoffBehavior.SnapshotAndReplace);

            var transformX = new DoubleAnimation(show ? 1.0 : 0.9, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            };
            var transformY = new DoubleAnimation(show ? 1.0 : 0.9, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            };
            var scaleTransform = (ScaleTransform)SelectionBackground.RenderTransform;
            scaleTransform.BeginAnimation(ScaleTransform.ScaleXProperty, transformX);
            scaleTransform.BeginAnimation(ScaleTransform.ScaleYProperty, transformY);
        }

        private void BeginIndicatorAnimation(bool show, double durationSeconds, double initialAxisOffset)
        {
            int version = ++_selectionAnimationVersion;
            IsSelectionVisualAnimating = true;

            SelectionIndicator.BeginAnimation(OpacityProperty, null);
            var translate = SelectionIndicator.RenderTransform as TranslateTransform ?? new TranslateTransform();
            translate.BeginAnimation(TranslateTransform.XProperty, null);
            translate.BeginAnimation(TranslateTransform.YProperty, null);
            SelectionIndicator.RenderTransform = translate;

            translate.X = _isVerticalOrientation ? 0.0 : initialAxisOffset;
            translate.Y = _isVerticalOrientation ? initialAxisOffset : 0.0;

            var easing = new CubicEase { EasingMode = EasingMode.EaseOut };
            var duration = new Duration(TimeSpan.FromSeconds(durationSeconds));
            var opacity = new DoubleAnimation(show ? 1.0 : 0.0, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            };
            opacity.Completed += (_, _) =>
            {
                if (version != _selectionAnimationVersion) return;
                SelectionIndicator.BeginAnimation(OpacityProperty, null);
                SelectionIndicator.Opacity = show ? 1.0 : 0.0;
                if (show)
                {
                    SelectionIndicator.RenderTransform = Transform.Identity;
                }
                else
                {
                    SelectionIndicator.Visibility = Visibility.Hidden;
                    SelectionIndicator.Opacity = 1.0;
                    SelectionIndicator.RenderTransform = Transform.Identity;
                }
                IsSelectionVisualAnimating = false;
            };

            SelectionIndicator.Opacity = show ? 0.0 : 1.0;
            SelectionIndicator.BeginAnimation(OpacityProperty, opacity, HandoffBehavior.SnapshotAndReplace);
            var translation = new DoubleAnimation(0.0, duration)
            {
                EasingFunction = easing,
                FillBehavior = FillBehavior.Stop
            };
            if (_isVerticalOrientation)
                translate.BeginAnimation(TranslateTransform.YProperty, translation, HandoffBehavior.SnapshotAndReplace);
            else
                translate.BeginAnimation(TranslateTransform.XProperty, translation, HandoffBehavior.SnapshotAndReplace);
        }

        /// <summary>
        /// 应用紧凑浮动栏模式：开启后隐藏常驻文字标签，并让图标在保持纵横比的前提下拉伸填满空出的区域。
        /// </summary>
        public void ApplyCompactMode(bool compact)
        {
            if (compact)
            {
                LabelTextBlock.Visibility = Visibility.Collapsed;
                ButtonImage.HorizontalAlignment = HorizontalAlignment.Stretch;
                ButtonImage.VerticalAlignment = VerticalAlignment.Stretch;
                ButtonImage.Stretch = Stretch.Uniform;
                ButtonImage.Width = double.NaN;
                ButtonImage.Height = double.NaN;
                ButtonImage.Margin = new Thickness(2);
            }
            else
            {
                LabelTextBlock.Visibility = Visibility.Visible;
                ButtonImage.HorizontalAlignment = HorizontalAlignment.Center;
                ButtonImage.VerticalAlignment = VerticalAlignment.Top;
                ButtonImage.Stretch = Stretch.Uniform;
                ButtonImage.Width = 24;
                ButtonImage.Height = 24;
                ButtonImage.Margin = new Thickness(0, 1, 0, 0);
            }
        }

        /// <summary>
        /// 切换选中/未选中的视觉偏移（选中上移 2px，未选中居中）。
        /// </summary>
        /// <param name="isSelected">是否处于选中态。</param>
        /// <param name="spec">弹簧手感；不传时用轻快档（小位移不需要慢速）。</param>
        public void SetSelectedVisualOffset(bool isSelected, SpringSpec? spec = null)
        {
            if (ButtonContent == null) return;

            // 边距随状态瞬时切换：每次切换只触发一次布局，逐帧位移交给弹簧在合成线程收敛。
            if (_isVerticalOrientation)
            {
                // 选定项：左边距归零，内容不动
                // 非选定项：恢复左边距，内容向左偏移2px居中
                ButtonBorder.Margin = isSelected
                    ? new Thickness(0, 0, 7, 0)
                    : new Thickness(2, 0, 7, 0);
            }
            else
            {
                // 选定项：上边距归零，内容不动
                // 非选定项：恢复上边距，内容下移2px居中
                ButtonBorder.Margin = isSelected
                    ? new Thickness(0, 0, 0, 7)
                    : new Thickness(0, 2, 0, 7);
            }

            var target = _isVerticalOrientation
                ? new Vector(isSelected ? 0 : -2, 0)
                : new Vector(0, isSelected ? 0 : 2);

            var spring = ContentSpring;
            var from = spring.CurrentOffset;

            // 已经稳稳停在目标上就不必再起一条弹簧（多数是启动后的第一次同步）。
            if (!spring.IsRunning && (from - target).Length < 0.5) return;

            // 起点与初速度都取自当前弹簧状态：动画中途再次切换是重定向，不会停一下重来。
            _ = spring.RunAsync(from, target, spring.CurrentVelocity, spec ?? SpringSpec.Snappy);
        }

        public event MouseButtonEventHandler ButtonMouseDown;
        public event MouseEventHandler ButtonMouseLeave;
        public event MouseButtonEventHandler ButtonMouseUp;

        public ToolbarImageButton()
        {
            InitializeComponent();
            ButtonPanel.Background = Brushes.Transparent;
            IsEnabledChanged += ToolbarImageButton_IsEnabledChanged;
            TapClickHelper.AttachTap(
                this,
                onTap: e =>
                {
                    if (!IsEnabled) return;
                    if (_lastPressedButton == this)
                    {
                        PressedBackground.Background = Brushes.Transparent;
                        _lastPressedButton = null;
                    }
                    ButtonMouseUp?.Invoke(this, e);
                },
                onPress: e =>
                {
                    if (!IsEnabled) return;
                    if (_lastPressedButton != null && _lastPressedButton != this)
                    {
                        _lastPressedButton.PressedBackground.Background = Brushes.Transparent;
                    }
                    _lastPressedButton = this;
                    PressedBackground.Background = new SolidColorBrush(Color.FromArgb(28, 24, 24, 27));
                    ButtonMouseDown?.Invoke(this, e);
                },
                onCancel: () =>
                {
                    if (_lastPressedButton == this)
                    {
                        PressedBackground.Background = Brushes.Transparent;
                        _lastPressedButton = null;
                    }
                    ButtonMouseLeave?.Invoke(this, new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount));
                });
        }

        private void ToolbarImageButton_IsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            var isEnabled = (bool)e.NewValue;
            ButtonImage.Opacity = isEnabled ? 1.0 : 0.5;
            LabelTextBlock.Opacity = isEnabled ? 1.0 : 0.5;
            ButtonPanel.IsEnabled = isEnabled;
        }

        private void ButtonPanel_MouseDown(object sender, MouseButtonEventArgs e)
        {
        }

        private void ButtonPanel_MouseLeave(object sender, MouseEventArgs e)
        {
        }

        private void ButtonPanel_MouseUp(object sender, MouseButtonEventArgs e)
        {
        }
    }
}
