using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class GitHubAuthException : Exception
    {
        public GitHubAuthException(string message)
            : base(message)
        {
        }
    }

    internal sealed class GitHubAuthService
    {
        internal const string DefaultClientId = "Ov23liAAniIzxPvnVxeu";
        internal const int BrowserFlowCallbackPort = 53682;
        internal const string BrowserFlowRedirectUri = "http://127.0.0.1:53682/callback";

        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly HttpClient _client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(20)
        };

        internal async Task<string> SignInWithBrowserAsync(
            string clientId,
            string clientSecret,
            Action onBrowserOpening = null,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(clientId))
                throw new GitHubAuthException("OAuth Client ID is required.");
            if (string.IsNullOrWhiteSpace(clientSecret))
                throw new GitHubAuthException("OAuth Client Secret is required for browser login.");

            string codeVerifier = CreateCodeVerifier();
            string codeChallenge = Base64UrlEncode(
                SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
            string state = Base64UrlEncode(RandomNumberGenerator.GetBytes(24));
            var callbackCompletion =
                new TaskCompletionSource<Dictionary<string, string>>(
                    TaskCreationOptions.RunContinuationsAsynchronously);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));
            using var server = new LoopbackHttpServer(
                BrowserFlowCallbackPort,
                request => HandleBrowserCallback(request, state, callbackCompletion),
                timeout.Token);

            string query =
                "client_id=" + Uri.EscapeDataString(clientId.Trim()) +
                "&redirect_uri=" + Uri.EscapeDataString(BrowserFlowRedirectUri) +
                "&scope=" + Uri.EscapeDataString("repo workflow read:user") +
                "&state=" + Uri.EscapeDataString(state) +
                "&allow_signup=true" +
                "&code_challenge=" + Uri.EscapeDataString(codeChallenge) +
                "&code_challenge_method=S256";
            string authorizeUrl = "https://github.com/login/oauth/authorize?" + query;
            Process.Start(new ProcessStartInfo(authorizeUrl) { UseShellExecute = true });
            onBrowserOpening?.Invoke();

            Dictionary<string, string> callback;
            try
            {
                callback = await callbackCompletion.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new GitHubAuthException("GitHub browser login timed out.");
            }

            callback.TryGetValue("error", out string callbackError);
            callback.TryGetValue("error_description", out string callbackDescription);
            if (!string.IsNullOrWhiteSpace(callbackError))
            {
                throw new GitHubAuthException(
                    string.IsNullOrWhiteSpace(callbackDescription)
                        ? "GitHub authorization failed: " + callbackError
                        : callbackDescription);
            }
            if (!callback.TryGetValue("code", out string code) || string.IsNullOrWhiteSpace(code))
                throw new GitHubAuthException("GitHub did not return an authorization code.");

            using var content = new FormUrlEncodedContent(new[]
            {
                new KeyValuePair<string, string>("client_id", clientId.Trim()),
                new KeyValuePair<string, string>("client_secret", clientSecret.Trim()),
                new KeyValuePair<string, string>("code", code),
                new KeyValuePair<string, string>("redirect_uri", BrowserFlowRedirectUri),
                new KeyValuePair<string, string>("code_verifier", codeVerifier)
            });
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://github.com/login/oauth/access_token")
            {
                Content = content
            };
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage response = await _client.SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new GitHubAuthException(
                    "GitHub token exchange failed: HTTP " + (int)response.StatusCode + ".");
            }

            GitHubAccessTokenResponse tokenResponse =
                JsonSerializer.Deserialize<GitHubAccessTokenResponse>(json, JsonOptions);
            if (!string.IsNullOrWhiteSpace(tokenResponse?.AccessToken))
                return tokenResponse.AccessToken;
            throw new GitHubAuthException(
                tokenResponse?.ErrorDescription ??
                ("GitHub token exchange failed: " + (tokenResponse?.Error ?? "unknown_error")));
        }

        internal async Task<GitHubDeviceCode> StartDeviceFlowAsync(
            string clientId,
            string scope = "repo workflow read:user",
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(clientId))
                throw new GitHubAuthException("OAuth Client ID is required.");

            using var content = new FormUrlEncodedContent(new[]
            {
                new System.Collections.Generic.KeyValuePair<string, string>("client_id", clientId.Trim()),
                new System.Collections.Generic.KeyValuePair<string, string>("scope", scope)
            });
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://github.com/login/device/code")
            {
                Content = content
            };
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new GitHubAuthException("GitHub device login failed: HTTP " + (int)response.StatusCode + ".");

            GitHubDeviceCode code = JsonSerializer.Deserialize<GitHubDeviceCode>(json, JsonOptions);
            if (code == null || string.IsNullOrWhiteSpace(code.DeviceCode) ||
                string.IsNullOrWhiteSpace(code.UserCode))
            {
                throw new GitHubAuthException("GitHub device login response was incomplete.");
            }
            return code;
        }

        internal async Task<string> WaitForTokenAsync(
            GitHubDeviceCode code,
            string clientId,
            Action<string> onStatus,
            CancellationToken cancellationToken)
        {
            if (code == null)
                throw new ArgumentNullException(nameof(code));

            int interval = Math.Max(5, code.Interval);
            var started = Stopwatch.StartNew();
            while (started.Elapsed.TotalSeconds < Math.Max(30, code.ExpiresIn))
            {
                cancellationToken.ThrowIfCancellationRequested();
                GitHubAccessTokenResponse response = await PollOnceAsync(
                        clientId,
                        code.DeviceCode,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(response?.AccessToken))
                    return response.AccessToken;

                string error = response?.Error ?? "unknown_error";
                if (string.Equals(error, "authorization_pending", StringComparison.OrdinalIgnoreCase))
                {
                    onStatus?.Invoke("authorization_pending");
                }
                else if (string.Equals(error, "slow_down", StringComparison.OrdinalIgnoreCase))
                {
                    interval += Math.Max(5, response?.Interval ?? 5);
                    onStatus?.Invoke("slow_down");
                }
                else if (string.Equals(error, "expired_token", StringComparison.OrdinalIgnoreCase))
                {
                    throw new GitHubAuthException("GitHub device code expired.");
                }
                else if (string.Equals(error, "access_denied", StringComparison.OrdinalIgnoreCase))
                {
                    throw new GitHubAuthException("GitHub authorization was denied.");
                }
                else
                {
                    throw new GitHubAuthException(
                        response?.ErrorDescription ??
                        ("GitHub authorization failed: " + error));
                }

                await Task.Delay(TimeSpan.FromSeconds(interval), cancellationToken).ConfigureAwait(false);
            }
            throw new GitHubAuthException("GitHub device code expired before authorization completed.");
        }

        internal async Task<string> TryGetGitHubCliTokenAsync(
            CancellationToken cancellationToken = default)
        {
            try
            {
                var startInfo = new ProcessStartInfo
                {
                    FileName = "gh",
                    Arguments = "auth token",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using Process process = Process.Start(startInfo);
                if (process == null)
                    return null;
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                string token = await process.StandardOutput.ReadToEndAsync(timeout.Token)
                    .ConfigureAwait(false);
                await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                if (process.ExitCode != 0)
                    return null;
                token = token.Trim();
                return string.IsNullOrWhiteSpace(token) ? null : token;
            }
            catch
            {
                return null;
            }
        }

        private async Task<GitHubAccessTokenResponse> PollOnceAsync(
            string clientId,
            string deviceCode,
            CancellationToken cancellationToken)
        {
            using var content = new FormUrlEncodedContent(new[]
            {
                new System.Collections.Generic.KeyValuePair<string, string>("client_id", clientId.Trim()),
                new System.Collections.Generic.KeyValuePair<string, string>("device_code", deviceCode),
                new System.Collections.Generic.KeyValuePair<string, string>(
                    "grant_type",
                    "urn:ietf:params:oauth:grant-type:device_code")
            });
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                "https://github.com/login/oauth/access_token")
            {
                Content = content
            };
            request.Headers.Accept.ParseAdd("application/json");
            using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            string json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw new GitHubAuthException("GitHub token polling failed: HTTP " + (int)response.StatusCode + ".");
            return JsonSerializer.Deserialize<GitHubAccessTokenResponse>(json, JsonOptions);
        }

        private static LoopbackHttpResponse HandleBrowserCallback(
            LoopbackHttpRequest request,
            string expectedState,
            TaskCompletionSource<Dictionary<string, string>> completion)
        {
            string target = request.Target ?? string.Empty;
            int queryIndex = target.IndexOf('?');
            string path = queryIndex >= 0 ? target.Substring(0, queryIndex) : target;
            if (!string.Equals(path, "/callback", StringComparison.OrdinalIgnoreCase))
            {
                return LoopbackHttpResponse.Text("Not found", 404);
            }

            Dictionary<string, string> query = ParseQuery(
                queryIndex >= 0 ? target.Substring(queryIndex + 1) : string.Empty);
            query.TryGetValue("state", out string state);
            if (!string.Equals(state, expectedState, StringComparison.Ordinal))
            {
                completion.TrySetException(new GitHubAuthException("OAuth state validation failed."));
                return LoopbackHttpResponse.Html(
                    BuildCallbackPage(
                        Loc.Get("OAuthBrowser_FailedTitle"),
                        Loc.Get("OAuthBrowser_StateFailed")),
                    stopServer: true);
            }

            completion.TrySetResult(query);
            bool failed = query.ContainsKey("error");
            return LoopbackHttpResponse.Html(
                failed
                    ? BuildCallbackPage(
                        Loc.Get("OAuthBrowser_FailedTitle"),
                        Loc.Get("OAuthBrowser_FailedBody"))
                    : BuildCallbackPage(
                        Loc.Get("OAuthBrowser_SuccessTitle"),
                        Loc.Get("OAuthBrowser_SuccessBody")),
                stopServer: true);
        }

        private static Dictionary<string, string> ParseQuery(string query)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string pair in (query ?? string.Empty).Split('&'))
            {
                if (string.IsNullOrWhiteSpace(pair))
                    continue;
                int equals = pair.IndexOf('=');
                string key = equals >= 0 ? pair.Substring(0, equals) : pair;
                string value = equals >= 0 ? pair.Substring(equals + 1) : string.Empty;
                result[Uri.UnescapeDataString(key.Replace('+', ' '))] =
                    Uri.UnescapeDataString(value.Replace('+', ' '));
            }
            return result;
        }

        private static string CreateCodeVerifier()
        {
            return Base64UrlEncode(RandomNumberGenerator.GetBytes(64));
        }

        private static string Base64UrlEncode(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static string BuildCallbackPage(string title, string message)
        {
            return "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\">" +
                   "<title>" + System.Net.WebUtility.HtmlEncode(title) + "</title></head>" +
                   "<body style=\"font-family:Segoe UI,sans-serif;background:#f2f3f0;color:#202522;display:flex;align-items:center;justify-content:center;min-height:100vh;margin:0\">" +
                   "<div style=\"background:#fff;border:1px solid #dde1db;border-radius:8px;padding:28px 32px;max-width:440px\">" +
                   "<h1 style=\"font-size:20px;margin:0 0 10px\">" + System.Net.WebUtility.HtmlEncode(title) + "</h1>" +
                   "<p style=\"margin:0;color:#69716b;line-height:1.6\">" + System.Net.WebUtility.HtmlEncode(message) + "</p>" +
                   "</div></body></html>";
        }
    }
}
