<<<<<<< net10 (ours)
using System;
||||||| net6 (base)
using iNKORE.UI.WPF.Modern.Common.IconKeys;
=======
using System;
using System.ComponentModel;
using iNKORE.UI.WPF.Modern.Common.IconKeys;
>>>>>>> net6 (incoming)
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Controls
{
    /// <summary>
    /// 设置卡片（纯 WPF，无第三方依赖）：图标 + 标题/说明 + 右侧开关。
    /// </summary>
    public partial class LabeledSettingsCard : UserControl
    {
<<<<<<< net10 (ours)
        /// <summary>内部开关。</summary>
        public SettingsSwitch ToggleSwitchControl => ToggleSwitch;
||||||| net6 (base)
        public iNKORE.UI.WPF.Modern.Controls.ToggleSwitch ToggleSwitchControl => ToggleSwitch;
=======
        private static readonly DependencyPropertyDescriptor ToggleSwitchIsOnDescriptor =
            DependencyPropertyDescriptor.FromProperty(
                iNKORE.UI.WPF.Modern.Controls.ToggleSwitch.IsOnProperty,
                typeof(iNKORE.UI.WPF.Modern.Controls.ToggleSwitch));

        public iNKORE.UI.WPF.Modern.Controls.ToggleSwitch ToggleSwitchControl => ToggleSwitch;
>>>>>>> net6 (incoming)

        public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(
            nameof(Header), typeof(string), typeof(LabeledSettingsCard), new PropertyMetadata(string.Empty, OnHeaderChanged));

        public string Header
        {
            get => (string)GetValue(HeaderProperty);
            set => SetValue(HeaderProperty, value);
        }

        private static void OnHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control && control.SettingsCard != null)
                control.SettingsCard.Header = e.NewValue;
        }

        public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(
            nameof(Description), typeof(string), typeof(LabeledSettingsCard), new PropertyMetadata(string.Empty, OnDescriptionChanged));

        public string Description
        {
            get => (string)GetValue(DescriptionProperty);
            set => SetValue(DescriptionProperty, value);
        }

<<<<<<< net10 (ours)
        private static void OnDescriptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control && control.DescriptionText != null)
            {
                control.DescriptionText.Visibility = string.IsNullOrEmpty(e.NewValue as string)
                    ? Visibility.Collapsed
                    : Visibility.Visible;
            }
        }

        /// <summary>字形字符串或 UIElement 图标内容。</summary>
||||||| net6 (base)
=======
        private static void OnDescriptionChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is LabeledSettingsCard control && control.SettingsCard != null)
                control.SettingsCard.Description = e.NewValue;
        }

>>>>>>> net6 (incoming)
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

        /// <summary>字符串直接作为字形显示。</summary>
        private static bool TryResolveGlyph(object value, out string glyph)
        {
            glyph = null;
            if (!(value is string text) || string.IsNullOrEmpty(text)) return false;
            glyph = text;
            return true;
        }

        public static readonly DependencyProperty IsOnProperty = DependencyProperty.Register(
<<<<<<< net10 (ours)
            nameof(IsOn), typeof(bool), typeof(LabeledSettingsCard),
            new PropertyMetadata(false, OnSwitchDisplayChanged));
||||||| net6 (base)
            nameof(IsOn), typeof(bool), typeof(LabeledSettingsCard), new PropertyMetadata(false));
=======
            nameof(IsOn), typeof(bool), typeof(LabeledSettingsCard), new PropertyMetadata(false, OnIsOnChanged));
>>>>>>> net6 (incoming)

        public bool IsOn
        {
            get => (bool)GetValue(IsOnProperty);
            set => SetValue(IsOnProperty, value);
        }

<<<<<<< net10 (ours)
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

||||||| net6 (base)
=======
        private static void OnIsOnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not LabeledSettingsCard control || control.ToggleSwitch == null)
                return;

            var value = (bool)e.NewValue;
            if (control.ToggleSwitch.IsOn != value)
                control.ToggleSwitch.IsOn = value;
        }

>>>>>>> net6 (incoming)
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

            // Mirror the initial dependency-property values directly into the child controls.
            // Subsequent updates are synchronized by dependency-property callbacks instead of
            // three per-instance RelativeSource bindings.
            SettingsCard.Header = Header;
            SettingsCard.Description = Description;
            ToggleSwitchIsOnDescriptor?.AddValueChanged(ToggleSwitch, ToggleSwitch_IsOnChanged);
            ToggleSwitch.IsOn = IsOn;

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

        private void ToggleSwitch_IsOnChanged(object sender, EventArgs e)
        {
            // Also mirror programmatic changes made through the public ToggleSwitchControl
            // property; the Routed Toggled event alone is not the dependency-property contract.
            if (IsOn != ToggleSwitch.IsOn)
                SetCurrentValue(IsOnProperty, ToggleSwitch.IsOn);
        }

        private void ToggleSwitch_Toggled(object sender, RoutedEventArgs e)
        {
            // Preserve the public Toggled event contract. IsOn synchronization is handled by
            // the dependency-property descriptor above for both user and programmatic changes.
            Toggled?.Invoke(this, e);
        }
    }
}
