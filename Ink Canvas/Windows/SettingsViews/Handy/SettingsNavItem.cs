using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    /// <summary>
    /// 左侧导航的扁平页面项。新导航用文字分节代替可展开分组，
    /// 因此这里只需要“图标 + 标题 + 选中态 + 可选徽标”，不再有子项。
    /// </summary>
    public class SettingsNavItem : Button
    {
        public static readonly DependencyProperty IconProperty =
            DependencyProperty.Register(nameof(Icon), typeof(object), typeof(SettingsNavItem),
                new PropertyMetadata(null));

        public static readonly DependencyProperty IsSelectedProperty =
            DependencyProperty.Register(nameof(IsSelected), typeof(bool), typeof(SettingsNavItem),
                new PropertyMetadata(false));

        public static readonly DependencyProperty BadgeVisibleProperty =
            DependencyProperty.Register(nameof(BadgeVisible), typeof(bool), typeof(SettingsNavItem),
                new PropertyMetadata(false));

        public static readonly DependencyProperty IsCompactProperty =
            DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(SettingsNavItem),
                new PropertyMetadata(false));

        public object Icon
        {
            get => GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        public bool IsSelected
        {
            get => (bool)GetValue(IsSelectedProperty);
            set => SetValue(IsSelectedProperty, value);
        }

        public bool BadgeVisible
        {
            get => (bool)GetValue(BadgeVisibleProperty);
            set => SetValue(BadgeVisibleProperty, value);
        }

        /// <summary>折叠导航时只显示图标，隐藏文字与徽标。</summary>
        public bool IsCompact
        {
            get => (bool)GetValue(IsCompactProperty);
            set => SetValue(IsCompactProperty, value);
        }
    }
}
