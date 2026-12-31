using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class LoginWindow : Window
    {
        private readonly GitHubApiClient _api;
        private readonly GitHubAuthService _auth;
        private readonly ReleaseManagerSettings _settings;
        private readonly ReleaseManagerSettingsStore _settingsStore;
        private readonly bool _autoStartLogin;
        private GitHubDeviceCode _deviceCode;
        private CancellationTokenSource _pollCancellation;
        private bool _completingLogin;

        internal LoginWindow(
            GitHubApiClient api,
            GitHubAuthService auth,
            ReleaseManagerSettings settings,
            ReleaseManagerSettingsStore settingsStore,
            bool autoStartLogin = false)
        {
            InitializeComponent();
            ModeTabs.SelectedIndex = 0;
            _api = api;
            _auth = auth;
            _settings = settings;
            _settingsStore = settingsStore;
            _autoStartLogin = autoStartLogin;
            RememberCheck.IsChecked = settings.RememberToken;
            Loaded += LoginWindow_Loaded;
            Closed += (_, _) => CancelPolling();
        }

        internal GitHubUser AuthenticatedUser { get; private set; }
        internal string AccessToken { get; private set; }
        internal bool RememberLogin { get; private set; }

        private void LoginWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_autoStartLogin)
                _ = StartDeviceLoginAsync();
        }

        private async void StartDeviceButton_Click(object sender, RoutedEventArgs e)
        {
            await StartDeviceLoginAsync();
        }

        private async Task StartDeviceLoginAsync()
        {
            CancelPolling();
            _pollCancellation = new CancellationTokenSource();
            HideMessage();
            SetLoginButtonsEnabled(false);
            try
            {
                string clientId = ResolveClientId();
                _deviceCode = await _auth.StartDeviceFlowAsync(
                    clientId,
                    cancellationToken: _pollCancellation.Token);
                UserCodeText.Text = _deviceCode.UserCode;
                DevicePanel.Visibility = Visibility.Visible;
                DeviceStatusText.Text = Loc.Get("Login_CodeCopied");
                OpenDeviceVerificationPage();
                _ = WaitForDeviceAuthorizationAsync(clientId, _deviceCode, _pollCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                SetLoginButtonsEnabled(true);
            }
            catch (Exception ex)
            {
                SetLoginButtonsEnabled(true);
                ShowMessage(ex.Message);
            }
        }

        private async Task WaitForDeviceAuthorizationAsync(
            string clientId,
            GitHubDeviceCode code,
            CancellationToken cancellationToken)
        {
            try
            {
                string token = await _auth.WaitForTokenAsync(
                    code,
                    clientId,
                    status => Dispatcher.Invoke(() =>
                    {
                        if (status == "slow_down")
                            DeviceStatusText.Text = Loc.Get("Login_SlowDown");
                    }),
                    cancellationToken);
                await CompleteTokenLoginAsync(token);
            }
            catch (OperationCanceledException)
            {
                // Dialog closed or a newer login attempt replaced this flow.
            }
            catch (Exception ex)
            {
                Dispatcher.Invoke(() =>
                {
                    SetLoginButtonsEnabled(true);
                    ShowMessage(ex.Message);
                });
            }
        }

        private async void TokenLoginButton_Click(object sender, RoutedEventArgs e)
        {
            await CompleteTokenLoginAsync(TokenBox.Password);
        }

        private async void ImportCliButton_Click(object sender, RoutedEventArgs e)
        {
            HideMessage();
            string token = await _auth.TryGetGitHubCliTokenAsync();
            if (string.IsNullOrWhiteSpace(token))
            {
                ShowMessage(Loc.Get("Login_CliNotFound"));
                return;
            }
            await CompleteTokenLoginAsync(token);
        }

        private async Task CompleteTokenLoginAsync(string token)
        {
            if (_completingLogin)
                return;
            token = (token ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(token))
            {
                ShowMessage(Loc.Get("Login_ErrorToken"));
                return;
            }

            _completingLogin = true;
            HideMessage();
            DeviceStatusText.Text = Loc.Get("Login_Validating");
            try
            {
                GitHubUser user = await _api.ValidateTokenAsync(token);
                RememberLogin = RememberCheck.IsChecked == true;
                _settings.OAuthClientId = ResolveClientId();
                _settings.RememberToken = RememberLogin;
                try
                {
                    _settingsStore.Save(_settings);
                    new CredentialStore("InkCanvas.ReleaseManager/GitHubOAuthClientSecret")
                        .DeleteToken();
                }
                catch
                {
                    // A settings or credential cleanup failure does not invalidate the login.
                }
                AuthenticatedUser = user;
                AccessToken = token;
                _api.SetToken(token);
                DialogResult = true;
                Close();
            }
            catch (Exception ex)
            {
                ShowMessage(Loc.Format("Login_ErrorValidate", ex.Message));
            }
            finally
            {
                _completingLogin = false;
                if (IsVisible)
                    SetLoginButtonsEnabled(true);
            }
        }

        private void OpenGitHubButton_Click(object sender, RoutedEventArgs e)
        {
            OpenDeviceVerificationPage();
        }

        private void CopyCodeButton_Click(object sender, RoutedEventArgs e)
        {
            if (_deviceCode?.UserCode != null)
                Clipboard.SetText(_deviceCode.UserCode);
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            CancelPolling();
            DialogResult = false;
        }

        private void OpenDeviceVerificationPage()
        {
            string url = _deviceCode?.VerificationUriComplete;
            if (string.IsNullOrWhiteSpace(url))
                url = _deviceCode?.VerificationUri;
            if (string.IsNullOrWhiteSpace(url))
                return;
            try
            {
                if (!string.IsNullOrWhiteSpace(_deviceCode.UserCode))
                    Clipboard.SetText(_deviceCode.UserCode);
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowMessage(Loc.Format("Login_ErrorOpenBrowser", ex.Message));
            }
        }

        private string ResolveClientId()
        {
            return string.IsNullOrWhiteSpace(_settings.OAuthClientId)
                ? GitHubAuthService.DefaultClientId
                : _settings.OAuthClientId.Trim();
        }

        private void SetLoginButtonsEnabled(bool enabled)
        {
            StartDeviceButton.IsEnabled = enabled;
        }

        private void CancelPolling()
        {
            try
            {
                _pollCancellation?.Cancel();
                _pollCancellation?.Dispose();
            }
            catch
            {
                // Ignore cancellation teardown failures.
            }
            _pollCancellation = null;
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
