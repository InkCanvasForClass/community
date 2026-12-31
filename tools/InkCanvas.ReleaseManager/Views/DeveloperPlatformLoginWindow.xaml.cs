using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class DeveloperPlatformLoginWindow : Window
    {
        private readonly string _baseUrl;
        private readonly DeveloperPlatformAuthService _auth = new DeveloperPlatformAuthService();
        private CancellationTokenSource _browserCancellation;
        private bool _started;

        internal DeveloperPlatformLoginWindow(string baseUrl)
        {
            InitializeComponent();
            _baseUrl = baseUrl;
            Loaded += (_, _) =>
            {
                if (_started)
                    return;
                _started = true;
                _ = StartBrowserLoginAsync();
            };
            Closed += (_, _) => CancelBrowser();
        }

        internal DeveloperPlatformSession Session { get; private set; }
        internal DeveloperPlatformUser User { get; private set; }

        private async void BrowserLoginButton_Click(object sender, RoutedEventArgs e)
        {
            await StartBrowserLoginAsync();
        }

        private async Task StartBrowserLoginAsync()
        {
            CancelBrowser();
            _browserCancellation = new CancellationTokenSource();
            HideMessage();
            BrowserLoginButton.IsEnabled = false;
            BrowserStatusText.Text = Loc.Get("PlatformLogin_WaitingBrowser");
            try
            {
                DeveloperPlatformSession session = await _auth.SignInWithBrowserAsync(
                    _baseUrl,
                    _browserCancellation.Token);
                await ValidateAndFinishAsync(session);
            }
            catch (OperationCanceledException)
            {
                BrowserStatusText.Text = Loc.Get("PlatformLogin_BrowserIdle");
            }
            catch (Exception ex)
            {
                BrowserStatusText.Text = Loc.Get("PlatformLogin_BrowserIdle");
                ShowMessage(Loc.Format("PlatformLogin_Error", ex.Message));
            }
            finally
            {
                if (IsVisible)
                    BrowserLoginButton.IsEnabled = true;
            }
        }

        private async void ManualLoginButton_Click(object sender, RoutedEventArgs e)
        {
            CancelBrowser();
            HideMessage();
            string access = AccessTokenBox.Password.Trim();
            string refresh = RefreshTokenBox.Password.Trim();
            if (string.IsNullOrWhiteSpace(access) && string.IsNullOrWhiteSpace(refresh))
            {
                ShowMessage(Loc.Get("PlatformLogin_ErrorEmpty"));
                return;
            }

            SetButtonsEnabled(false);
            try
            {
                await ValidateAndFinishAsync(new DeveloperPlatformSession
                {
                    AccessToken = access,
                    RefreshToken = refresh
                });
            }
            catch (Exception ex)
            {
                ShowMessage(Loc.Format("PlatformLogin_Error", ex.Message));
            }
            finally
            {
                if (IsVisible)
                    SetButtonsEnabled(true);
            }
        }

        private async Task ValidateAndFinishAsync(DeveloperPlatformSession session)
        {
            var client = new DeveloperPlatformClient(_baseUrl);
            client.SetCredentials(session?.AccessToken, session?.RefreshToken);
            DeveloperPlatformUser user = await client.GetCurrentUserAsync();
            Session = client.GetSession();
            User = user;
            DialogResult = true;
            Close();
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelBrowser();
            DialogResult = false;
        }

        private void SetButtonsEnabled(bool enabled)
        {
            BrowserLoginButton.IsEnabled = enabled;
            ManualLoginButton.IsEnabled = enabled;
        }

        private void CancelBrowser()
        {
            try
            {
                _browserCancellation?.Cancel();
                _browserCancellation?.Dispose();
            }
            catch
            {
                // Ignore cancellation cleanup failures.
            }
            _browserCancellation = null;
        }

        private void ShowMessage(string message)
        {
            MessageText.Text = message ?? string.Empty;
            MessageText.Visibility = string.IsNullOrWhiteSpace(message)
                ? Visibility.Collapsed
                : Visibility.Visible;
        }

        private void HideMessage()
        {
            MessageText.Visibility = Visibility.Collapsed;
        }
    }
}
