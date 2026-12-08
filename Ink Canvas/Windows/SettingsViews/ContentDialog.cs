using System;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HandyControl.Themes;
using Ink_Canvas.Windows.SettingsViews.Helpers;

namespace Ink_Canvas.Windows.SettingsViews.Handy
{
    public enum ContentDialogResult
    {
        None,
        Primary,
        Secondary
    }

    public enum ContentDialogButton
    {
        None,
        Primary,
        Secondary,
        Close
    }

    public sealed class ContentDialogButtonClickDeferral
    {
        public void Complete()
        {
        }
    }

    public class ContentDialogButtonClickEventArgs : EventArgs
    {
        public bool Cancel { get; set; }

        public ContentDialogButtonClickDeferral GetDeferral() => new ContentDialogButtonClickDeferral();
    }

    /// <summary>
    /// 轻量 ContentDialog 替代品（原 iNKORE ContentDialog）：在一个独立的 HandyControls 模态窗口里
    /// 显示 Title + Content + 按钮行。只用于设置页里的少量交互（重命名、确认、自定义内容）。
    /// </summary>
    public class ContentDialog : ContentControl
    {
        public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
            nameof(Title), typeof(object), typeof(ContentDialog), new PropertyMetadata(null));

        public static readonly DependencyProperty PrimaryButtonTextProperty = DependencyProperty.Register(
            nameof(PrimaryButtonText), typeof(string), typeof(ContentDialog), new PropertyMetadata(null));

        public static readonly DependencyProperty SecondaryButtonTextProperty = DependencyProperty.Register(
            nameof(SecondaryButtonText), typeof(string), typeof(ContentDialog), new PropertyMetadata(null));

        public static readonly DependencyProperty CloseButtonTextProperty = DependencyProperty.Register(
            nameof(CloseButtonText), typeof(string), typeof(ContentDialog), new PropertyMetadata(null));

        public static readonly DependencyProperty DefaultButtonProperty = DependencyProperty.Register(
            nameof(DefaultButton), typeof(ContentDialogButton), typeof(ContentDialog), new PropertyMetadata(ContentDialogButton.None));

        public static readonly DependencyProperty IsPrimaryButtonEnabledProperty = DependencyProperty.Register(
            nameof(IsPrimaryButtonEnabled), typeof(bool), typeof(ContentDialog), new PropertyMetadata(true, OnButtonEnabledChanged));

        public static readonly DependencyProperty IsSecondaryButtonEnabledProperty = DependencyProperty.Register(
            nameof(IsSecondaryButtonEnabled), typeof(bool), typeof(ContentDialog), new PropertyMetadata(true, OnButtonEnabledChanged));

        private HandyControl.Controls.Window _window;
        private Button _primaryButton;
        private Button _secondaryButton;
        private Button _closeButton;
        private ContentDialogResult _result;
        private bool _closed;

        public object Title
        {
            get => GetValue(TitleProperty);
            set => SetValue(TitleProperty, value);
        }

        public string PrimaryButtonText
        {
            get => (string)GetValue(PrimaryButtonTextProperty);
            set => SetValue(PrimaryButtonTextProperty, value);
        }

        public string SecondaryButtonText
        {
            get => (string)GetValue(SecondaryButtonTextProperty);
            set => SetValue(SecondaryButtonTextProperty, value);
        }

        public string CloseButtonText
        {
            get => (string)GetValue(CloseButtonTextProperty);
            set => SetValue(CloseButtonTextProperty, value);
        }

        public ContentDialogButton DefaultButton
        {
            get => (ContentDialogButton)GetValue(DefaultButtonProperty);
            set => SetValue(DefaultButtonProperty, value);
        }

        public bool IsPrimaryButtonEnabled
        {
            get => (bool)GetValue(IsPrimaryButtonEnabledProperty);
            set => SetValue(IsPrimaryButtonEnabledProperty, value);
        }

        public bool IsSecondaryButtonEnabled
        {
            get => (bool)GetValue(IsSecondaryButtonEnabledProperty);
            set => SetValue(IsSecondaryButtonEnabledProperty, value);
        }

        /// <summary>模态窗口的所有者；为空时使用当前活动窗口。</summary>
        public Window Owner { get; set; }

        public event EventHandler<ContentDialogButtonClickEventArgs> PrimaryButtonClick;
        public event EventHandler<ContentDialogButtonClickEventArgs> SecondaryButtonClick;
        public event EventHandler<ContentDialogButtonClickEventArgs> CloseButtonClick;

        public Task<ContentDialogResult> ShowAsync()
        {
            _result = ContentDialogResult.None;
            _closed = false;

            var owner = Owner ?? Application.Current?.MainWindow;
            var panel = new StackPanel
            {
                Margin = new Thickness(24),
                MinWidth = 320,
                MaxWidth = ReadDoubleResource("ContentDialogMaxWidth", 548)
            };

            if (Title != null)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = Title.ToString(),
                    FontSize = 20,
                    FontWeight = FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 0, 0, 16)
                });
            }

            if (Content is UIElement contentElement)
            {
                // ContentControl 会把 Content 设成自己的逻辑子元素，直接 Add 到 panel 会抛
                // “元素已经是另一个元素的逻辑子元素”。先断开，再挂进对话框内容面板。
                Content = null;
                panel.Children.Add(contentElement);
            }
            else if (Content != null)
            {
                panel.Children.Add(new TextBlock { Text = Content.ToString(), TextWrapping = TextWrapping.Wrap });
            }

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 24, 0, 0)
            };

            _closeButton = CreateButton(CloseButtonText, () => RaiseButton(CloseButtonClick, ContentDialogResult.None));
            _secondaryButton = CreateButton(SecondaryButtonText, () => RaiseButton(SecondaryButtonClick, ContentDialogResult.Secondary));
            _primaryButton = CreateButton(PrimaryButtonText, () => RaiseButton(PrimaryButtonClick, ContentDialogResult.Primary));
            if (_closeButton != null) buttons.Children.Add(_closeButton);
            if (_secondaryButton != null) buttons.Children.Add(_secondaryButton);
            if (_primaryButton != null) buttons.Children.Add(_primaryButton);
            if (buttons.Children.Count > 0) panel.Children.Add(buttons);

            _window = new HandyControl.Controls.Window
            {
                Title = Title != null ? Title.ToString() : string.Empty,
                Content = panel,
                SizeToContent = SizeToContent.WidthAndHeight,
                WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                ShowMaxButton = false,
                ShowMinButton = false,
                Topmost = owner != null && owner.Topmost
            };
            if (owner != null) _window.Owner = owner;
            _window.Resources.MergedDictionaries.Add(new ThemeResources());
            _window.Resources.MergedDictionaries.Add(new Theme());
            ApplyTheme(_window);
            _window.Closed += (s, e) => { _closed = true; _window = null; };
            _window.KeyDown += Window_KeyDown;
            UpdateButtonEnabled();
            _window.ShowDialog();
            return Task.FromResult(_result);
        }

        public void Hide()
        {
            if (_window == null || _closed) return;
            _result = ContentDialogResult.None;
            _window.Close();
        }

        private static void OnButtonEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            ((ContentDialog)d).UpdateButtonEnabled();
        }

        private void UpdateButtonEnabled()
        {
            if (_primaryButton != null) _primaryButton.IsEnabled = IsPrimaryButtonEnabled;
            if (_secondaryButton != null) _secondaryButton.IsEnabled = IsSecondaryButtonEnabled;
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                RaiseButton(CloseButtonClick, ContentDialogResult.None);
                e.Handled = true;
                return;
            }

            if (e.Key != Key.Enter) return;
            if (DefaultButton == ContentDialogButton.Primary) RaiseButton(PrimaryButtonClick, ContentDialogResult.Primary);
            else if (DefaultButton == ContentDialogButton.Secondary) RaiseButton(SecondaryButtonClick, ContentDialogResult.Secondary);
            else RaiseButton(CloseButtonClick, ContentDialogResult.None);
            e.Handled = true;
        }

        private void RaiseButton(EventHandler<ContentDialogButtonClickEventArgs> handler, ContentDialogResult result)
        {
            var args = new ContentDialogButtonClickEventArgs();
            handler?.Invoke(this, args);
            if (args.Cancel || _closed || _window == null) return;
            _result = result;
            _window.Close();
        }

        private static Button CreateButton(string text, Action action)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var button = new Button
            {
                Content = text,
                MinWidth = 88,
                Height = 32,
                Margin = new Thickness(8, 0, 0, 0),
                Padding = new Thickness(12, 0, 12, 0)
            };
            button.Click += (s, e) => action();
            return button;
        }

        private double ReadDoubleResource(string key, double fallback)
        {
            if (Resources.Contains(key) && Resources[key] is double value) return value;
            return fallback;
        }

        private static void ApplyTheme(Window window)
        {
            try
            {
                var theme = SettingsManager.Settings?.Appearance?.Theme ?? 2;
                ThemeManager.SetRequestedTheme(window, theme == 1 ? ElementTheme.Dark : ElementTheme.Light);
            }
            catch
            {
                // 主题应用失败不影响对话框可用性。
            }
        }
    }
}
