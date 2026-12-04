using System.Windows;
using System.Windows.Controls.Primitives;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 纯 WPF 开关控件（无第三方依赖），替代旧的 iNKORE <c>ui:ToggleSwitch</c>。
    /// 视觉样式见 Themes/SettingsSwitch.xaml，控件库内所有页面统一使用它，避免重复定义模板。
    /// </summary>
    public class SettingsSwitch : ToggleButton
    {
        private bool _syncing;

        public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
            nameof(IsOn), typeof(bool), typeof(SettingsSwitch),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnIsOnChanged));

        /// <summary>与 IsChecked 等价的布尔值，便于沿用旧代码的 IsOn 写法。</summary>
        public bool IsOn
        {
            get => (bool)GetValue(IsOnProperty);
            set => SetValue(IsOnProperty, value);
        }

        /// <summary>用户交互导致的开关变化（等价于 Checked/Unchecked 的合并事件）。</summary>
        public event RoutedEventHandler Toggled;

        private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            var toggle = (SettingsSwitch)d;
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
