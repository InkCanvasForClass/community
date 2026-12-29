using HandyControl.Themes;
using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ink_Canvas.Windows
{
    internal sealed class CriticalUpdateWindow : HandyChromeWindow
    {
        private readonly Func<Task<bool>> _ensureReadyAsync;
        private readonly Func<bool> _installAction;
        private readonly Action _exitAction;
        private readonly Button _installButton;
        private readonly Button _exitButton;
        private readonly TextBlock _statusText;
        private bool _ready;
        private bool _busy;
        private bool _allowClose;

        public CriticalUpdateWindow(
            Window owner,
            string currentVersion,
            string targetVersion,
            string reason,
            DateTimeOffset? deadline,
            bool initiallyReady,
            Func<Task<bool>> ensureReadyAsync,
            Func<bool> installAction,
            Action exitAction)
        {
            _ready = initiallyReady;
            _ensureReadyAsync = ensureReadyAsync ?? throw new ArgumentNullException(nameof(ensureReadyAsync));
            _installAction = installAction ?? throw new ArgumentNullException(nameof(installAction));
            _exitAction = exitAction ?? throw new ArgumentNullException(nameof(exitAction));

            Resources.MergedDictionaries.Add(new Theme());
            Title = T("RequiredUpdate_Title", "Update Required");
            ShowNonClientArea = true;
            ShowTitle = true;
            ShowMinButton = false;
            ShowMaxButton = false;
            ShowCloseButton = false;
            NonClientAreaHeight = 40;
            Width = 520;
            SizeToContent = SizeToContent.Height;
            MinHeight = 260;
            MaxHeight = 620;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            WindowStartupLocation = owner != null
                ? WindowStartupLocation.CenterOwner
                : WindowStartupLocation.CenterScreen;
            Topmost = true;
            UseLayoutRounding = true;
            SnapsToDevicePixels = true;
            if (owner != null)
                Owner = owner;

            SetResourceReference(ForegroundProperty, "PrimaryTextBrush");
            _statusText = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 13,
                Margin = new Thickness(0, 12, 0, 0),
                Visibility = Visibility.Collapsed
            };
            _statusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");

            _installButton = BuildButton(
                initiallyReady
                    ? T("RequiredUpdate_InstallNow", "Install and Restart")
                    : T("RequiredUpdate_DownloadNow", "Download Update"),
                primary: true);
            _installButton.Click += InstallButton_Click;

            _exitButton = BuildButton(
                T("RequiredUpdate_Exit", "Exit App"),
                primary: false);
            _exitButton.Click += ExitButton_Click;

            Content = BuildContent(
                currentVersion,
                targetVersion,
                reason,
                deadline);
            ApplyChromeAppearance(SettingsManager.Settings);
            Closing += OnWindowClosing;
            Loaded += (_, __) =>
            {
                try
                {
                    Activate();
                    _installButton.Focus();
                }
                catch
                {
                }
            };
        }

        private UIElement BuildContent(
            string currentVersion,
            string targetVersion,
            string reason,
            DateTimeOffset? deadline)
        {
            var root = new Grid
            {
                Margin = new Thickness(24, 18, 24, 22)
            };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var icon = new TextBlock
            {
                Text = "\uE7BA",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 28,
                Margin = new Thickness(0, 0, 14, 0),
                VerticalAlignment = VerticalAlignment.Top
            };
            icon.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
            Grid.SetRow(icon, 0);
            Grid.SetColumn(icon, 0);
            root.Children.Add(icon);

            var heading = new TextBlock
            {
                Text = T("RequiredUpdate_Title", "Update Required"),
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap
            };
            heading.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            Grid.SetRow(heading, 0);
            Grid.SetColumn(heading, 1);
            root.Children.Add(heading);

            string effectiveReason = string.IsNullOrWhiteSpace(reason)
                ? T("RequiredUpdate_DefaultReason", "This version must be updated before continuing.")
                : reason.Trim();
            string message = string.Format(
                T(
                    "RequiredUpdate_Body",
                    "Version {0} must be updated to {1} before the app can continue.\n\nReason: {2}"),
                string.IsNullOrWhiteSpace(currentVersion) ? "UNKNOWN" : currentVersion,
                targetVersion ?? string.Empty,
                effectiveReason);
            if (deadline.HasValue)
            {
                message += "\n\n" + string.Format(
                    T("RequiredUpdate_Deadline", "Update deadline: {0}"),
                    deadline.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm"));
            }

            var messageBlock = new TextBlock
            {
                Text = message,
                TextWrapping = TextWrapping.Wrap,
                FontSize = 14,
                LineHeight = 22
            };
            messageBlock.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
            var messageScroller = new ScrollViewer
            {
                Content = messageBlock,
                MaxHeight = 320,
                Margin = new Thickness(0, 16, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            };
            Grid.SetRow(messageScroller, 1);
            Grid.SetColumn(messageScroller, 0);
            Grid.SetColumnSpan(messageScroller, 2);
            root.Children.Add(messageScroller);

            Grid.SetRow(_statusText, 2);
            Grid.SetColumn(_statusText, 0);
            Grid.SetColumnSpan(_statusText, 2);
            root.Children.Add(_statusText);

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                Margin = new Thickness(0, 20, 0, 0)
            };
            _exitButton.Margin = new Thickness(0, 0, 8, 0);
            buttons.Children.Add(_exitButton);
            buttons.Children.Add(_installButton);
            Grid.SetRow(buttons, 3);
            Grid.SetColumn(buttons, 0);
            Grid.SetColumnSpan(buttons, 2);
            root.Children.Add(buttons);
            return root;
        }

        private Button BuildButton(string text, bool primary)
        {
            var button = new Button
            {
                Content = text,
                MinWidth = 108,
                MinHeight = 34
            };
            if (primary)
                button.SetResourceReference(StyleProperty, "ButtonPrimary");
            return button;
        }

        private async void InstallButton_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            _busy = true;
            _installButton.IsEnabled = false;
            _statusText.Visibility = Visibility.Visible;
            try
            {
                if (!_ready)
                {
                    _statusText.Text = T(
                        "RequiredUpdate_Downloading",
                        "Preparing the update...");
                    bool downloaded = false;
                    try
                    {
                        downloaded = await _ensureReadyAsync();
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"CriticalUpdate | 重试下载失败: {ex.Message}",
                            LogHelper.LogType.Error);
                    }
                    if (!downloaded)
                    {
                        _statusText.Text = T(
                            "RequiredUpdate_DownloadFailed",
                            "The update download failed. Check the network and retry, or exit the app.");
                        _statusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
                        return;
                    }
                    _ready = true;
                    _installButton.Content = T(
                        "RequiredUpdate_InstallNow",
                        "Install and Restart");
                }

                _statusText.SetResourceReference(TextBlock.ForegroundProperty, "PrimaryTextBrush");
                _statusText.Text = T(
                    "RequiredUpdate_Installing",
                    "Starting the updater...");
                _allowClose = true;
                bool started = false;
                try
                {
                    started = _installAction();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"CriticalUpdate | 启动更新失败: {ex.Message}",
                        LogHelper.LogType.Error);
                }
                if (started)
                {
                    Close();
                    return;
                }

                _allowClose = false;
                _statusText.Text = T(
                    "RequiredUpdate_InstallFailed",
                    "The updater could not be started. Retry or exit the app.");
                _statusText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
            }
            finally
            {
                _busy = false;
                _installButton.IsEnabled = true;
            }
        }

        private void ExitButton_Click(object sender, RoutedEventArgs e)
        {
            _allowClose = true;
            try
            {
                _exitAction();
            }
            finally
            {
                try { Close(); } catch { }
            }
        }

        private void OnWindowClosing(object sender, CancelEventArgs e)
        {
            if (_allowClose) return;
            e.Cancel = true;
        }

        private static string T(string key, string fallback)
        {
            return Strings.GetStringOrFallback(key, fallback);
        }
    }
}
