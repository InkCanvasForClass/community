using HandyControl.Themes;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Media;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Native HandyControls message window used by the application-level dialog helper.
    /// The window is owned by the caller and can be shown modally or non-modally.
    /// </summary>
    internal sealed class AppMessageBoxWindow : HandyChromeWindow
    {
        private const double WindowWidth = 380;
        private const double MessageMaxHeight = 300;

        private Button _okButton;
        private Button _yesButton;
        private Button _noButton;
        private Button _cancelButton;
        private Button _defaultButton;
        private readonly MessageBoxImage _icon;

        public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;

        public string OkButtonText
        {
            get => _okButton?.Content?.ToString();
            set
            {
                if (_okButton != null) _okButton.Content = value;
            }
        }

        public string YesButtonText
        {
            get => _yesButton?.Content?.ToString();
            set
            {
                if (_yesButton != null) _yesButton.Content = value;
            }
        }

        public string NoButtonText
        {
            get => _noButton?.Content?.ToString();
            set
            {
                if (_noButton != null) _noButton.Content = value;
            }
        }

        public string CancelButtonText
        {
            get => _cancelButton?.Content?.ToString();
            set
            {
                if (_cancelButton != null) _cancelButton.Content = value;
            }
        }

        public AppMessageBoxWindow(
            Window owner,
            string messageText,
            string caption,
            MessageBoxButton button,
            MessageBoxImage icon,
            MessageBoxResult defaultResult)
        {
            _icon = icon;

            Resources.MergedDictionaries.Add(new Theme());

            Title = caption ?? string.Empty;
            ShowNonClientArea = true;
            ShowTitle = !string.IsNullOrWhiteSpace(caption);
            ShowMinButton = false;
            ShowMaxButton = false;
            ShowCloseButton = true;
            NonClientAreaHeight = ShowTitle ? 40 : 36;
            TitleMargin = new Thickness(8, 0, 0, 0);
            Width = WindowWidth;
            SizeToContent = SizeToContent.Height;
            MinHeight = 120;
            MaxHeight = 560;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = owner != null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen;
            Topmost = owner != null && owner.Topmost;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;

            if (owner != null)
            {
                Owner = owner;
            }

            SetResourceReference(ForegroundProperty, "PrimaryTextBrush");

            Content = BuildContent(messageText, button, icon, defaultResult);
            ApplyChromeAppearance(SettingsManager.Settings);
            Loaded += OnWindowLoaded;
            ContentRendered += OnWindowContentRendered;
        }

        public void CloseWithResult(MessageBoxResult result)
        {
            Result = result;
            Close();
        }

        private Grid BuildContent(
            string messageText,
            MessageBoxButton button,
            MessageBoxImage icon,
            MessageBoxResult defaultResult)
        {
            var root = new Grid
            {
                Margin = new Thickness(20, 18, 20, 20),
                MinWidth = 320
            };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var iconInfo = GetIconInfo(icon);
            var hasIcon = iconInfo.HasValue;

            if (hasIcon)
            {
                var iconElement = new TextBlock
                {
                    Text = iconInfo.Value.Glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 24,
                    Margin = new Thickness(0, 0, 12, 0),
                    VerticalAlignment = VerticalAlignment.Top
                };
                iconElement.SetResourceReference(TextBlock.ForegroundProperty, iconInfo.Value.BrushKey);
                Grid.SetRow(iconElement, 0);
                Grid.SetColumn(iconElement, 0);
                root.Children.Add(iconElement);
            }

            var message = new TextBlock
            {
                Text = messageText ?? string.Empty,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                LineHeight = 21,
                VerticalAlignment = VerticalAlignment.Top
            };
            message.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");

            var messageHost = new ScrollViewer
            {
                Content = message,
                MaxHeight = MessageMaxHeight,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(messageHost, 0);
            Grid.SetColumn(messageHost, hasIcon ? 1 : 0);
            if (!hasIcon) Grid.SetColumnSpan(messageHost, 2);
            root.Children.Add(messageHost);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 18, 0, 0)
            };

            BuildButtons(buttons, button, defaultResult);
            Grid.SetRow(buttons, 1);
            Grid.SetColumn(buttons, 0);
            Grid.SetColumnSpan(buttons, 2);
            root.Children.Add(buttons);

            return root;
        }

        private void BuildButtons(StackPanel host, MessageBoxButton button, MessageBoxResult defaultResult)
        {
            var okText = CommonStrings.Common_OK;
            var cancelText = CommonStrings.Common_Cancel;
            var yesText = Strings.GetStringOrFallback("Yes", "Yes");
            var noText = Strings.GetStringOrFallback("No", "No");

            switch (button)
            {
                case MessageBoxButton.OK:
                    _okButton = CreateButton(okText, MessageBoxResult.OK, primary: true, isDefault: true, isCancel: false);
                    AddButton(host, _okButton);
                    break;

                case MessageBoxButton.OKCancel:
                {
                    bool cancelDefault = defaultResult == MessageBoxResult.Cancel;
                    _okButton = CreateButton(okText, MessageBoxResult.OK, !cancelDefault, !cancelDefault, false);
                    _cancelButton = CreateButton(cancelText, MessageBoxResult.Cancel, cancelDefault, cancelDefault, true);
                    AddButton(host, _okButton);
                    AddButton(host, _cancelButton);
                    break;
                }

                case MessageBoxButton.YesNo:
                {
                    bool noDefault = defaultResult == MessageBoxResult.No;
                    _yesButton = CreateButton(yesText, MessageBoxResult.Yes, !noDefault, !noDefault, false);
                    _noButton = CreateButton(noText, MessageBoxResult.No, noDefault, noDefault, false);
                    AddButton(host, _yesButton);
                    AddButton(host, _noButton);
                    break;
                }

                case MessageBoxButton.YesNoCancel:
                {
                    bool noDefault = defaultResult == MessageBoxResult.No;
                    bool cancelDefault = defaultResult == MessageBoxResult.Cancel;
                    _yesButton = CreateButton(yesText, MessageBoxResult.Yes, !noDefault && !cancelDefault, !noDefault && !cancelDefault, false);
                    _noButton = CreateButton(noText, MessageBoxResult.No, noDefault, noDefault, false);
                    _cancelButton = CreateButton(cancelText, MessageBoxResult.Cancel, cancelDefault, cancelDefault, true);
                    AddButton(host, _yesButton);
                    AddButton(host, _noButton);
                    AddButton(host, _cancelButton);
                    break;
                }

                default:
                    throw new NotSupportedException($"Unsupported message box button set: {button}");
            }
        }

        private Button CreateButton(
            string content,
            MessageBoxResult result,
            bool primary,
            bool isDefault,
            bool isCancel)
        {
            var button = new Button
            {
                Content = content,
                MinWidth = 76,
                MinHeight = 30,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = isDefault,
                IsCancel = isCancel
            };

            if (primary)
            {
                button.SetResourceReference(StyleProperty, "ButtonPrimary");
            }

            button.Click += (_, __) =>
            {
                Result = result;
                Close();
            };

            if (isDefault)
            {
                _defaultButton = button;
            }

            return button;
        }

        private static void AddButton(Panel panel, Button button)
        {
            if (button != null) panel.Children.Add(button);
        }

        private void OnWindowLoaded(object sender, RoutedEventArgs e)
        {
            if (ShowActivated)
            {
                _defaultButton?.Focus();
            }

            GetSystemSound(_icon)?.Play();
        }

        private void OnWindowContentRendered(object sender, EventArgs e)
        {
            if (WindowStartupLocation == WindowStartupLocation.Manual)
            {
                ClampToWorkArea();
            }
        }

        private void ClampToWorkArea()
        {
            try
            {
                if (ActualWidth <= 0 || ActualHeight <= 0) return;
                if (!IsFinite(Left) || !IsFinite(Top)) return;

                var hwnd = new WindowInteropHelper(this).Handle;
                if (hwnd == IntPtr.Zero) return;

                var screen = System.Windows.Forms.Screen.FromHandle(hwnd);
                if (screen == null) return;

                var dpi = VisualTreeHelper.GetDpi(this);
                double workLeft = screen.WorkingArea.Left / dpi.PixelsPerDip;
                double workTop = screen.WorkingArea.Top / dpi.PixelsPerDip;
                double workRight = screen.WorkingArea.Right / dpi.PixelsPerDip;
                double workBottom = screen.WorkingArea.Bottom / dpi.PixelsPerDip;

                double left = Left;
                double top = Top;
                if (left + ActualWidth > workRight) left = workRight - ActualWidth;
                if (top + ActualHeight > workBottom) top = workBottom - ActualHeight;
                if (left < workLeft) left = workLeft;
                if (top < workTop) top = workTop;

                const double epsilon = 0.5;
                if (Math.Abs(left - Left) > epsilon) Left = left;
                if (Math.Abs(top - Top) > epsilon) Top = top;
            }
            catch
            {
                // A positioning failure must not break the dialog itself.
            }
        }

        private static (string Glyph, string BrushKey)? GetIconInfo(MessageBoxImage icon)
        {
            switch (icon)
            {
                case MessageBoxImage.Error:
                    return (FluentGlyphs.ErrorBadge, "DangerBrush");
                case MessageBoxImage.Warning:
                    return (FluentGlyphs.Warning, "WarningBrush");
                case MessageBoxImage.Information:
                    return (FluentGlyphs.Info, "InfoBrush");
                case MessageBoxImage.Question:
                    return (FluentGlyphs.Question, "PrimaryBrush");
                default:
                    return null;
            }
        }

        private static SystemSound GetSystemSound(MessageBoxImage icon)
        {
            switch (icon)
            {
                case MessageBoxImage.Error:
                    return SystemSounds.Hand;
                case MessageBoxImage.Warning:
                    return SystemSounds.Exclamation;
                case MessageBoxImage.Information:
                    return SystemSounds.Asterisk;
                case MessageBoxImage.Question:
                    return SystemSounds.Question;
                default:
                    return null;
            }
        }

        private static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }
    }
}
