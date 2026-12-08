using System.Windows;
using System.Windows.Controls.Primitives;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 开关控件，替代 iNKORE 的 <c>ui:ToggleSwitch</c>：保留旧 API（IsOn / Toggled），
    /// 底色与滑块由 SettingsComponents.xaml 中的隐式样式绘制。
    /// </summary>
    public class Switch : ToggleButton
    {
        private bool _syncing;

        public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
            nameof(IsOn), typeof(bool), typeof(Switch),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOnChanged));

        public static readonly DependencyProperty OnContentProperty = DependencyProperty.Register(
            nameof(OnContent), typeof(object), typeof(Switch), new PropertyMetadata(null));

        public static readonly DependencyProperty OffContentProperty = DependencyProperty.Register(
            nameof(OffContent), typeof(object), typeof(Switch), new PropertyMetadata(null));

        public Switch()
        {
            Width = 44;
            Height = 22;
            Cursor = System.Windows.Input.Cursors.Hand;
            VerticalAlignment = VerticalAlignment.Center;
        }

        /// <summary>与 IsChecked 等价的布尔值，便于沿用旧代码的 IsOn 写法。</summary>
        public bool IsOn
        {
            get => (bool)GetValue(IsOnProperty);
            set => SetValue(IsOnProperty, value);
        }

        /// <summary>兼容旧 ToggleSwitch 的 OnContent/OffContent 写法（本控件不绘制文字）。</summary>
        public object OnContent
        {
            get => GetValue(OnContentProperty);
            set => SetValue(OnContentProperty, value);
        }

        public object OffContent
        {
            get => GetValue(OffContentProperty);
            set => SetValue(OffContentProperty, value);
        }

        public event RoutedEventHandler Toggled;

        private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var toggle = (Switch)d;
            if (toggle._syncing) return;
            toggle._syncing = true;
            toggle.SetCurrentValue(IsCheckedProperty, e.NewValue);
            toggle._syncing = false;
        }

        protected override void OnChecked(RoutedEventArgs e)
        {
            base.OnChecked(e);
            SyncBack(true);
            Toggled?.Invoke(this, e);
        }

        protected override void OnUnchecked(RoutedEventArgs e)
        {
            base.OnUnchecked(e);
            SyncBack(false);
            Toggled?.Invoke(this, e);
        }

        private void SyncBack(bool value)
        {
            if (_syncing) return;
            _syncing = true;
            SetCurrentValue(IsOnProperty, value);
            _syncing = false;
        }
    }
}
