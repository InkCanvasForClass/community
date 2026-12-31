using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class GitHubApiException : Exception
    {
        public GitHubApiException(
            HttpStatusCode statusCode,
            string apiMessage,
            string documentationUrl,
            string requestDescription)
            : base(BuildMessage(statusCode, apiMessage, documentationUrl, requestDescription))
        {
            StatusCode = statusCode;
            ApiMessage = apiMessage;
            DocumentationUrl = documentationUrl;
        }

        public HttpStatusCode StatusCode { get; }
        public string ApiMessage { get; }
        public string DocumentationUrl { get; }

        private static string BuildMessage(
            HttpStatusCode statusCode,
            string apiMessage,
            string documentationUrl,
            string requestDescription)
        {
            string message = "GitHub API " + (int)statusCode + " " + statusCode;
            if (!string.IsNullOrWhiteSpace(apiMessage))
                message += ": " + apiMessage;
            if (!string.IsNullOrWhiteSpace(requestDescription))
                message += " (" + requestDescription + ")";
            if (!string.IsNullOrWhiteSpace(documentationUrl))
                message += " · " + documentationUrl;
            return message;
        }
    }

    internal sealed class GitHubApiClient
    {
        private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        };

        private readonly HttpClient _apiClient;
        private readonly HttpClient _downloadClient;

        internal GitHubApiClient()
        {
            _apiClient = new HttpClient
            {
                BaseAddress = new Uri("https://api.github.com/"),
                Timeout = TimeSpan.FromSeconds(30)
            };
            _apiClient.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvas-ReleaseManager/1.0");
            _apiClient.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
            _apiClient.DefaultRequestHeaders.TryAddWithoutValidation(
                "X-GitHub-Api-Version",
                "2022-11-28");

            _downloadClient = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.All
            })
            {
                Timeout = TimeSpan.FromSeconds(90)
            };
            _downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvas-ReleaseManager/1.0");
        }

        internal string Token { get; private set; }

        internal void SetToken(string token)
        {
            Token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        }

        internal async Task<GitHubUser> ValidateTokenAsync(
            string token,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(token))
                throw new ArgumentException("GitHub token is empty.", nameof(token));
            using HttpRequestMessage request = CreateRequest(
                HttpMethod.Get,
                "user",
                token: token.Trim());
            return await SendAsync<GitHubUser>(request, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<GitHubUser> GetCurrentUserAsync(
            CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, "user", requireAuth: true);
            return await SendAsync<GitHubUser>(request, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<GitHubRepository> GetRepositoryAsync(
            string repository,
            CancellationToken cancellationToken = default)
        {
            using HttpRequestMessage request = CreateRequest(
                HttpMethod.Get,
                "repos/" + NormalizeRepositoryPath(repository));
            return await SendAsync<GitHubRepository>(request, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<List<GitHubRelease>> GetReleasesAsync(
            string repository,
            int perPage = 100,
            CancellationToken cancellationToken = default)
        {
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/releases?per_page=" + Math.Clamp(perPage, 1, 100).ToString(CultureInfo.InvariantCulture);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path);
            return await SendAsync<List<GitHubRelease>>(request, cancellationToken).ConfigureAwait(false) ??
                   new List<GitHubRelease>();
        }

        internal async Task<GitHubRelease> GetReleaseByTagAsync(
            string repository,
            string tag,
            CancellationToken cancellationToken = default)
        {
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/releases/tags/" + Uri.EscapeDataString(tag ?? string.Empty);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path);
            try
            {
                return await SendAsync<GitHubRelease>(request, cancellationToken).ConfigureAwait(false);
            }
            catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        internal async Task<List<GitHubTag>> GetTagsAsync(
            string repository,
            int perPage = 100,
            CancellationToken cancellationToken = default)
        {
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/tags?per_page=" + Math.Clamp(perPage, 1, 100).ToString(CultureInfo.InvariantCulture);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path);
            return await SendAsync<List<GitHubTag>>(request, cancellationToken).ConfigureAwait(false) ??
                   new List<GitHubTag>();
        }

        internal async Task<GitHubBranch> GetBranchAsync(
            string repository,
            string branch,
            CancellationToken cancellationToken = default)
        {
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/branches/" + Uri.EscapeDataString(branch ?? string.Empty);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path);
            try
            {
                return await SendAsync<GitHubBranch>(request, cancellationToken).ConfigureAwait(false);
            }
            catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        internal async Task<GitHubGitRef> GetTagRefAsync(
            string repository,
            string tag,
            CancellationToken cancellationToken = default)
        {
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/git/ref/tags/" + Uri.EscapeDataString(tag ?? string.Empty);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path);
            try
            {
                return await SendAsync<GitHubGitRef>(request, cancellationToken).ConfigureAwait(false);
            }
            catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        internal async Task<GitHubGitRef> CreateTagAsync(
            string repository,
            string tag,
            string sha,
            CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object>
            {
                ["ref"] = "refs/tags/" + tag,
                ["sha"] = sha
            };
            using HttpRequestMessage request = CreateRequest(
                HttpMethod.Post,
                "repos/" + NormalizeRepositoryPath(repository) + "/git/refs",
                body,
                requireAuth: true);
            return await SendAsync<GitHubGitRef>(request, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<GitHubWorkflowRunsResponse> GetWorkflowRunsAsync(
            string repository,
            string workflowFile,
            int perPage = 30,
            CancellationToken cancellationToken = default)
        {
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/actions/workflows/" + Uri.EscapeDataString(workflowFile ?? string.Empty) +
                          "/runs?per_page=" + Math.Clamp(perPage, 1, 100).ToString(CultureInfo.InvariantCulture);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, path);
            return await SendAsync<GitHubWorkflowRunsResponse>(request, cancellationToken).ConfigureAwait(false) ??
                   new GitHubWorkflowRunsResponse();
        }

        internal async Task DispatchWorkflowAsync(
            string repository,
            string workflowFile,
            string branch,
            IReadOnlyDictionary<string, string> inputs,
            CancellationToken cancellationToken = default)
        {
            var body = new Dictionary<string, object>
            {
                ["ref"] = branch,
                ["inputs"] = inputs ?? new Dictionary<string, string>()
            };
            string path = "repos/" + NormalizeRepositoryPath(repository) +
                          "/actions/workflows/" + Uri.EscapeDataString(workflowFile ?? string.Empty) +
                          "/dispatches";
            using HttpRequestMessage request = CreateRequest(
                HttpMethod.Post,
                path,
                body,
                requireAuth: true);
            await SendNoContentAsync(request, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<GitHubContentFile> GetFileAsync(
            string repository,
            string path,
            string branch,
            CancellationToken cancellationToken = default)
        {
            string encodedPath = string.Join(
                "/",
                (path ?? string.Empty)
                    .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(Uri.EscapeDataString));
            string requestPath = "repos/" + NormalizeRepositoryPath(repository) +
                                 "/contents/" + encodedPath +
                                 "?ref=" + Uri.EscapeDataString(branch ?? string.Empty);
            using HttpRequestMessage request = CreateRequest(HttpMethod.Get, requestPath);
            try
            {
                return await SendAsync<GitHubContentFile>(request, cancellationToken).ConfigureAwait(false);
            }
            catch (GitHubApiException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
        }

        internal async Task<GitHubContentUpdateResult> PutFileAsync(
            string repository,
            string path,
            string branch,
            string base64Content,
            string commitMessage,
            string existingSha,
            CancellationToken cancellationToken = default)
        {
            string encodedPath = string.Join(
                "/",
                (path ?? string.Empty)
                    .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(Uri.EscapeDataString));
            var body = new Dictionary<string, object>
            {
                ["message"] = commitMessage,
                ["content"] = base64Content,
                ["branch"] = branch
            };
            if (!string.IsNullOrWhiteSpace(existingSha))
                body["sha"] = existingSha;

            string requestPath = "repos/" + NormalizeRepositoryPath(repository) +
                                 "/contents/" + encodedPath;
            using HttpRequestMessage request = CreateRequest(
                HttpMethod.Put,
                requestPath,
                body,
                requireAuth: true);
            return await SendAsync<GitHubContentUpdateResult>(request, cancellationToken).ConfigureAwait(false);
        }

        internal async Task<byte[]> DownloadBytesAsync(
            string url,
            int maximumBytes = 32 * 1024 * 1024,
            CancellationToken cancellationToken = default)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException("Download URL must be an absolute HTTPS URL.");
            }

            using HttpResponseMessage response = await _downloadClient.GetAsync(
                    uri,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new InvalidOperationException(
                    "Download failed with HTTP " + (int)response.StatusCode + " " + response.StatusCode + ".");
            }
            if (response.Content.Headers.ContentLength.HasValue &&
                response.Content.Headers.ContentLength.Value > maximumBytes)
            {
                throw new InvalidOperationException("Download exceeds the configured size limit.");
            }

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            using var buffer = new System.IO.MemoryStream();
            byte[] chunk = new byte[81920];
            while (true)
            {
                int read = await stream.ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken)
                    .ConfigureAwait(false);
                if (read <= 0)
                    break;
                if (buffer.Length + read > maximumBytes)
                    throw new InvalidOperationException("Download exceeds the configured size limit.");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }

        private HttpRequestMessage CreateRequest(
            HttpMethod method,
            string path,
            object body = null,
            bool requireAuth = false,
            string token = null)
        {
            string effectiveToken = token ?? Token;
            if (requireAuth && string.IsNullOrWhiteSpace(effectiveToken))
                throw new InvalidOperationException("GitHub login is required for this operation.");

            var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative));
            if (!string.IsNullOrWhiteSpace(effectiveToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Bearer",
                    effectiveToken.Trim());
            }
            if (body != null)
            {
                string json = JsonSerializer.Serialize(body, JsonOptions);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }
            return request;
        }

        private async Task<T> SendAsync<T>(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await _apiClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
            string content = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
                throw CreateException(response, content, request);
            if (string.IsNullOrWhiteSpace(content))
                return default;
            return JsonSerializer.Deserialize<T>(content, JsonOptions);
        }

        private async Task SendNoContentAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            using HttpResponseMessage response = await _apiClient.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return;
            string content = await response.Content.ReadAsStringAsync(cancellationToken)
                .ConfigureAwait(false);
            throw CreateException(response, content, request);
        }

        private static GitHubApiException CreateException(
            HttpResponseMessage response,
            string content,
            HttpRequestMessage request)
        {
            string message = null;
            string documentationUrl = null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(content);
                if (document.RootElement.TryGetProperty("message", out JsonElement messageElement))
                    message = messageElement.GetString();
                if (document.RootElement.TryGetProperty("documentation_url", out JsonElement docsElement))
                    documentationUrl = docsElement.GetString();
            }
            catch
            {
                if (!string.IsNullOrWhiteSpace(content) && content.Length < 300)
                    message = content.Trim();
            }

            string description = request.Method.Method + " " + request.RequestUri?.PathAndQuery;
            return new GitHubApiException(
                response.StatusCode,
                message,
                documentationUrl,
                description);
        }

        private static string NormalizeRepositoryPath(string repository)
        {
            string[] parts = (repository ?? string.Empty)
                .Split(new[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
                throw new ArgumentException("Repository must use owner/name format.", nameof(repository));
            return Uri.EscapeDataString(parts[0]) + "/" + Uri.EscapeDataString(parts[1]);
        }
    }
}
