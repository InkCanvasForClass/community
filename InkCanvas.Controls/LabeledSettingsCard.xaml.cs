using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 设置卡片（纯 WPF，无第三方依赖）：图标 + 标题/说明 + 右侧开关。
    /// 属性与旧 iNKORE 版本保持兼容，页面迁移期间可原样使用。
    /// </summary>
    public partial class LabeledSettingsCard : UserControl
    {
        /// <summary>内部开关（替代旧的 iNKORE ToggleSwitch 属性）。</summary>
        public SettingsSwitch ToggleSwitchControl => ToggleSwitch;

        public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
            nameof(Header), typeof(string), typeof(LabeledSettingsCard), new PropertyMetadata(string.Empty));

        public string Header
        {
            get => (string)GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(string), typeof(LabeledSettingsCard), new PropertyMetadata(string.Empty, OnDescriptionChanged));

        public string Description
        {
            get => (string)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

        private static void OnDescriptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control && control.DescriptionText != null)
            {
                control.DescriptionText.Visibility = string.IsNullOrEmpty(e.NewValue as string)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        /// <summary>字形或任意图标内容：字符串按 Segoe 字形显示，UIElement 直接显示；也接受旧 iNKORE FontIconData（按 Glyph 反射）。</summary>
        public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
            nameof(Icon), typeof(object), typeof(LabeledSettingsCard), new PropertyMetadata(null, OnIconChanged));

        public object Icon
        {
            get => GetValue(IconProperty);
            set => SetValue(IconProperty, value);
        }

        private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control) control.ApplyIcon();
        }

        public static readonly DependencyProperty IconSourceProperty = DependencyProperty.Register(
            nameof(IconSource), typeof(ImageSource), typeof(LabeledSettingsCard), new PropertyMetadata(null, OnIconChanged));

        public ImageSource IconSource
        {
            get => (ImageSource)GetValue(IconSourceProperty);
            set => SetValue(IconSourceProperty, value);
        }

        public static readonly DependencyProperty HeaderIconProperty = DependencyProperty.Register(
            nameof(HeaderIcon), typeof(object), typeof(LabeledSettingsCard), new PropertyMetadata(null, OnIconChanged));

        public object HeaderIcon
        {
            get => GetValue(HeaderIconProperty);
            set => SetValue(HeaderIconProperty, value);
        }

        /// <summary>把来源解析成最小的图标展示；无来源时隐藏图标列。</summary>
        private void ApplyIcon()
        {
            if (IconHost == null) return;

            GlyphText.Visibility = Visibility.Collapsed;
            IconImage.Visibility = Visibility.Collapsed;
            IconContent.Visibility = Visibility.Collapsed;
            IconContent.Content = null;

            if (IconSource != null)
            {
                IconImage.Source = IconSource;
                IconImage.Visibility = Visibility.Visible;
            }
            else if (TryResolveGlyph(Icon, out var glyph))
            {
                GlyphText.Text = glyph;
                GlyphText.Visibility = Visibility.Visible;
            }
            else if (Icon is UIElement iconElement)
            {
                IconContent.Content = iconElement;
                IconContent.Visibility = Visibility.Visible;
            }
            else if (HeaderIcon is UIElement headerElement)
            {
                IconContent.Content = headerElement;
                IconContent.Visibility = Visibility.Visible;
            }
            else if (TryResolveGlyph(HeaderIcon, out var headerGlyph))
            {
                GlyphText.Text = headerGlyph;
                GlyphText.Visibility = Visibility.Visible;
            }
            else if (Icon != null || HeaderIcon != null)
            {
                IconContent.Content = HeaderIcon ?? Icon;
                IconContent.Visibility = Visibility.Visible;
            }

            var hasIcon = GlyphText.Visibility == Visibility.Visible
                          || IconImage.Visibility == Visibility.Visible
                          || IconContent.Visibility == Visibility.Visible;
            IconHost.Visibility = hasIcon ? Visibility.Visible : Visibility.Collapsed;
        }

        /// <summary>字符串直接当字形；其它对象（如旧 iNKORE FontIconData）反射取 Glyph 属性。</summary>
        private static bool TryResolveGlyph(object value, out string glyph)
        {
            glyph = null;
            if (value == null) return false;
            if (value is string text)
            {
                if (string.IsNullOrEmpty(text)) return false;
                glyph = text;
                return true;
            }

            var property = value.GetType().GetProperty("Glyph", BindingFlags.Public | BindingFlags.Instance);
            if (property == null) return false;
            var raw = property.GetValue(value);
            if (raw is char ch)
            {
                glyph = ch.ToString();
                return true;
            }
            var str = raw as string;
            if (string.IsNullOrEmpty(str)) return false;
            glyph = str;
            return true;
        }

        public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
            nameof(IsOn), typeof(bool), typeof(LabeledSettingsCard),
            new PropertyMetadata(false, OnSwitchDisplayChanged));

        public bool IsOn
        {
            get => (bool)GetValue(IsOnProperty);
            set => SetValue(IsOnProperty, value);
        }

        /// <summary>在开关左侧显示明确的“已开启/已关闭”状态文字。</summary>
        public static readonly DependencyProperty ShowSwitchStateProperty = DependencyProperty.Register(
            nameof(ShowSwitchState), typeof(bool), typeof(LabeledSettingsCard),
            new PropertyMetadata(false, OnSwitchDisplayChanged));

        public bool ShowSwitchState
        {
            get => (bool)GetValue(ShowSwitchStateProperty);
            set => SetValue(ShowSwitchStateProperty, value);
        }

        public static readonly DependencyProperty StateOnTextProperty = DependencyProperty.Register(
            nameof(StateOnText), typeof(string), typeof(LabeledSettingsCard),
            new PropertyMetadata("已开启", OnSwitchDisplayChanged));

        public string StateOnText
        {
            get => (string)GetValue(StateOnTextProperty);
            set => SetValue(StateOnTextProperty, value);
        }

        public static readonly DependencyProperty StateOffTextProperty = DependencyProperty.Register(
            nameof(StateOffText), typeof(string), typeof(LabeledSettingsCard),
            new PropertyMetadata("已关闭", OnSwitchDisplayChanged));

        public string StateOffText
        {
            get => (string)GetValue(StateOffTextProperty);
            set => SetValue(StateOffTextProperty, value);
        }

        public static readonly DependencyProperty ShowWhenProperty = DependencyProperty.Register(
            nameof(ShowWhen), typeof(bool), typeof(LabeledSettingsCard), new PropertyMetadata(true, OnShowWhenChanged));

        public bool ShowWhen
        {
            get => (bool)GetValue(ShowWhenProperty);
            set => SetValue(ShowWhenProperty, value);
        }

        private static void OnShowWhenChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control)
                control.Visibility = (bool)e.NewValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public static readonly DependencyProperty SwitchNameProperty = DependencyProperty.Register(
            nameof(SwitchName), typeof(string), typeof(LabeledSettingsCard), new PropertyMetadata(string.Empty, OnSwitchNameChanged));

        public string SwitchName
        {
            get => (string)GetValue(SwitchNameProperty);
            set => SetValue(SwitchNameProperty, value);
        }

        private static void OnSwitchNameChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control && control.ToggleSwitch != null)
                control.ToggleSwitch.Name = e.NewValue as string;
        }

        public event RoutedEventHandler Toggled;

        public LabeledSettingsCard()
        {
            InitializeComponent();
            Loaded += LabeledSettingsCard_Loaded;
            DescriptionText.Visibility = Visibility.Collapsed;
            UpdateSwitchStateDisplay();
        }

        private void LabeledSettingsCard_Loaded(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrEmpty(SwitchName))
                ToggleSwitch.Name = SwitchName;
            DescriptionText.Visibility = string.IsNullOrEmpty(Description) ? Visibility.Collapsed : Visibility.Visible;
            ApplyIcon();
            UpdateSwitchStateDisplay();
        }

        private static void OnSwitchDisplayChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control)
                control.UpdateSwitchStateDisplay();
        }

        private void UpdateSwitchStateDisplay()
        {
            if (SwitchStateText == null) return;
            SwitchStateText.Visibility = ShowSwitchState ? Visibility.Visible : Visibility.Collapsed;
            if (ShowSwitchState)
                SwitchStateText.Text = IsOn ? StateOnText : StateOffText;
        }

        private void ToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            Toggled?.Invoke(this, e);
        }
    }
}
