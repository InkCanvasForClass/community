using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class LoginWindow : Window
    {
        private const string OAuthSecretCredentialTarget =
            "InkCanvas.ReleaseManager/GitHubOAuthClientSecret";

        private readonly GitHubApiClient _api;
        private readonly GitHubAuthService _auth;
        private readonly ReleaseManagerSettings _settings;
        private readonly ReleaseManagerSettingsStore _settingsStore;
        private readonly CredentialStore _secretStore = new CredentialStore(OAuthSecretCredentialTarget);
        private readonly bool _autoStartBrowserLogin;
        private GitHubDeviceCode _deviceCode;
        private CancellationTokenSource _pollCancellation;
        private CancellationTokenSource _browserLoginCancellation;
        private bool _completingLogin;
        private bool _syncingClientId;

        internal LoginWindow(
            GitHubApiClient api,
            GitHubAuthService auth,
            ReleaseManagerSettings settings,
            ReleaseManagerSettingsStore settingsStore,
            bool autoStartBrowserLogin = false)
        {
            InitializeComponent();
            ModeTabs.SelectedIndex = 0;
            _api = api;
            _auth = auth;
            _settings = settings;
            _settingsStore = settingsStore;
            _autoStartBrowserLogin = autoStartBrowserLogin;
            _syncingClientId = true;
            ClientIdBox.Text = settings.OAuthClientId ?? string.Empty;
            DeviceClientIdBox.Text = ClientIdBox.Text;
            _syncingClientId = false;
            RememberCheck.IsChecked = settings.RememberToken;
            Loaded += LoginWindow_Loaded;
            Closed += (_, _) =>
            {
                CancelPolling();
                CancelBrowserLogin();
            };
        }

        internal GitHubUser AuthenticatedUser { get; private set; }
        internal string AccessToken { get; private set; }
        internal bool RememberLogin { get; private set; }

        private void LoginWindow_Loaded(object sender, RoutedEventArgs e)
        {
            string secret = Environment.GetEnvironmentVariable("INKCANVAS_GITHUB_CLIENT_SECRET");
            if (string.IsNullOrWhiteSpace(secret) && _secretStore.TryReadToken(out string storedSecret))
                secret = storedSecret;
            if (!string.IsNullOrWhiteSpace(secret))
                SecretBox.Password = secret.Trim();

            if (_autoStartBrowserLogin &&
                !string.IsNullOrWhiteSpace(ClientIdBox.Text) &&
                !string.IsNullOrWhiteSpace(SecretBox.Password))
            {
                _ = StartBrowserLoginAsync();
            }
        }

        private void ClientIdBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncingClientId || DeviceClientIdBox == null)
                return;
            _syncingClientId = true;
            DeviceClientIdBox.Text = ClientIdBox.Text;
            _syncingClientId = false;
        }

        private void DeviceClientIdBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (_syncingClientId || ClientIdBox == null)
                return;
            _syncingClientId = true;
            ClientIdBox.Text = DeviceClientIdBox.Text;
            _syncingClientId = false;
        }

        private async void BrowserLoginButton_Click(object sender, RoutedEventArgs e)
        {
            await StartBrowserLoginAsync();
        }

        private async Task StartBrowserLoginAsync()
        {
            string clientId = (ClientIdBox.Text ?? string.Empty).Trim();
            string clientSecret = SecretBox.Password.Trim();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                ShowMessage(Loc.Get("Login_ErrorClientId"));
                ModeTabs.SelectedIndex = 0;
                return;
            }
            if (string.IsNullOrWhiteSpace(clientSecret))
            {
                ShowMessage(Loc.Get("Login_ErrorClientSecret"));
                ModeTabs.SelectedIndex = 0;
                return;
            }

            CancelPolling();
            CancelBrowserLogin();
            _browserLoginCancellation = new CancellationTokenSource();
            HideMessage();
            SetLoginButtonsEnabled(false);
            BrowserStatusText.Text = Loc.Get("Login_WaitingBrowser");
            try
            {
                string token = await _auth.SignInWithBrowserAsync(
                    clientId,
                    clientSecret,
                    () => Dispatcher.Invoke(() =>
                    {
                        BrowserStatusText.Text = Loc.Get("Login_BrowserOpened");
                    }),
                    _browserLoginCancellation.Token);
                await CompleteTokenLoginAsync(token);
            }
            catch (OperationCanceledException)
            {
                BrowserStatusText.Text = Loc.Get("Login_BrowserIdle");
            }
            catch (Exception ex)
            {
                BrowserStatusText.Text = Loc.Get("Login_BrowserIdle");
                ShowMessage(Loc.Format("Login_ErrorBrowser", ex.Message));
            }
            finally
            {
                if (IsVisible)
                    SetLoginButtonsEnabled(true);
            }
        }

        private void CopyCallbackButton_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Clipboard.SetText(GitHubAuthService.BrowserFlowRedirectUri);
            }
            catch
            {
                // Clipboard failures do not block login.
            }
        }

        private async void StartDeviceButton_Click(object sender, RoutedEventArgs e)
        {
            string clientId = (DeviceClientIdBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(clientId))
            {
                ShowMessage(Loc.Get("Login_ErrorClientId"));
                return;
            }

            CancelPolling();
            _pollCancellation = new CancellationTokenSource();
            HideMessage();
            StartDeviceButton.IsEnabled = false;
            try
            {
                _deviceCode = await _auth.StartDeviceFlowAsync(
                    clientId,
                    cancellationToken: _pollCancellation.Token);
                UserCodeText.Text = _deviceCode.UserCode;
                DevicePanel.Visibility = Visibility.Visible;
                DeviceStatusText.Text = Loc.Get("Login_WaitingBrowser");
                OpenDeviceVerificationPage();
                _ = WaitForDeviceAuthorizationAsync(clientId, _deviceCode, _pollCancellation.Token);
            }
            catch (OperationCanceledException)
            {
                StartDeviceButton.IsEnabled = true;
            }
            catch (Exception ex)
            {
                StartDeviceButton.IsEnabled = true;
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
                    StartDeviceButton.IsEnabled = true;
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
                string clientId = !string.IsNullOrWhiteSpace(ClientIdBox.Text)
                    ? ClientIdBox.Text
                    : DeviceClientIdBox.Text;
                _settings.OAuthClientId = (clientId ?? string.Empty).Trim();
                _settings.RememberToken = RememberLogin;
                try
                {
                    _settingsStore.Save(_settings);
                    string secret = SecretBox.Password.Trim();
                    if (RememberLogin && !string.IsNullOrWhiteSpace(secret))
                        _secretStore.WriteToken(secret);
                    else
                        _secretStore.DeleteToken();
                }
                catch
                {
                    // A settings or credential write failure does not invalidate the login.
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
            CancelBrowserLogin();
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
                if (string.IsNullOrWhiteSpace(_deviceCode.VerificationUriComplete) &&
                    !string.IsNullOrWhiteSpace(_deviceCode.UserCode))
                {
                    Clipboard.SetText(_deviceCode.UserCode);
                }
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowMessage(Loc.Format("Login_ErrorOpenBrowser", ex.Message));
            }
        }

        private void SetLoginButtonsEnabled(bool enabled)
        {
            BrowserLoginButton.IsEnabled = enabled;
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

        private void CancelBrowserLogin()
        {
            try
            {
                _browserLoginCancellation?.Cancel();
                _browserLoginCancellation?.Dispose();
            }
            catch
            {
                // Ignore cancellation teardown failures.
            }
            _browserLoginCancellation = null;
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
