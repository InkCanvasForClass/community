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
    internal sealed class DeveloperPlatformException : Exception
    {
        public DeveloperPlatformException(string message, bool isAuthenticationFailure = false)
            : base(message)
        {
            IsAuthenticationFailure = isAuthenticationFailure;
        }

        public bool IsAuthenticationFailure { get; }
    }

    internal sealed class DeveloperPlatformClient
    {
        private readonly HttpClient _client = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(25)
        };
        private string _baseUrl;

        internal DeveloperPlatformClient(string baseUrl)
        {
            _baseUrl = NormalizeBaseUrl(baseUrl);
            _client.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvas-ReleaseManager/1.0");
            _client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        }

        internal string AccessToken { get; private set; }
        internal string RefreshToken { get; private set; }
        internal bool HasCredentials =>
            !string.IsNullOrWhiteSpace(AccessToken) || !string.IsNullOrWhiteSpace(RefreshToken);

        internal void Configure(string baseUrl)
        {
            _baseUrl = NormalizeBaseUrl(baseUrl);
        }

        internal void SetCredentials(string accessToken, string refreshToken)
        {
            AccessToken = string.IsNullOrWhiteSpace(accessToken) ? string.Empty : accessToken.Trim();
            RefreshToken = string.IsNullOrWhiteSpace(refreshToken) ? string.Empty : refreshToken.Trim();
        }

        internal void ClearCredentials()
        {
            AccessToken = string.Empty;
            RefreshToken = string.Empty;
        }

        internal DeveloperPlatformSession GetSession()
        {
            return new DeveloperPlatformSession
            {
                AccessToken = AccessToken ?? string.Empty,
                RefreshToken = RefreshToken ?? string.Empty
            };
        }

        internal async Task<DeveloperPlatformUser> GetCurrentUserAsync(
            CancellationToken cancellationToken = default)
        {
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    "accounts/user/me/",
                    cancellationToken)
                .ConfigureAwait(false);
            JsonElement root = document.RootElement;
            return new DeveloperPlatformUser
            {
                Id = ReadString(root, "id", "user_id"),
                Username = ReadString(root, "username", "login", "handle"),
                Name = ReadString(root, "name", "display_name", "full_name"),
                Email = ReadString(root, "email")
            };
        }

        internal async Task<List<DeveloperPlatformSoftware>> GetSoftwaresAsync(
            CancellationToken cancellationToken = default)
        {
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    "distribute/softwares/",
                    cancellationToken)
                .ConfigureAwait(false);
            var result = new List<DeveloperPlatformSoftware>();
            foreach (JsonElement item in EnumerateItems(document.RootElement))
            {
                string id = ReadString(item, "id", "software_id");
                if (string.IsNullOrWhiteSpace(id))
                    continue;
                result.Add(new DeveloperPlatformSoftware
                {
                    Id = id,
                    Name = ReadString(item, "name", "software_name"),
                    Role = ReadString(item, "role", "member_role")
                });
            }
            return result;
        }

        internal async Task<DeveloperTelemetryStats> GetTelemetryStatsAsync(
            string softwareId,
            CancellationToken cancellationToken = default)
        {
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    "telemetry/data/stats/?software=" + Uri.EscapeDataString(softwareId ?? string.Empty),
                    cancellationToken)
                .ConfigureAwait(false);
            JsonElement root = document.RootElement;
            return new DeveloperTelemetryStats
            {
                TotalCount = ReadLong(root, "total_count", "count"),
                UniqueDevices = ReadLong(root, "unique_devices", "device_count"),
                VersionDistribution = ParseDistribution(root, "version_distribution", "version"),
                EnvironmentDistribution = ParseDistribution(
                    root,
                    "environment_distribution",
                    "environment"),
                OsDistribution = ParseDistribution(root, "os_distribution", "os")
            };
        }

        internal async Task<List<DeveloperTelemetryIssue>> GetTelemetryIssuesAsync(
            string softwareId,
            CancellationToken cancellationToken = default)
        {
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    "telemetry/issues/?software=" + Uri.EscapeDataString(softwareId ?? string.Empty),
                    cancellationToken)
                .ConfigureAwait(false);
            var result = new List<DeveloperTelemetryIssue>();
            foreach (JsonElement item in EnumerateItems(document.RootElement))
            {
                result.Add(new DeveloperTelemetryIssue
                {
                    Id = ReadString(item, "id", "issue_id"),
                    Title = ReadString(item, "title", "message", "fingerprint"),
                    Priority = ReadString(item, "priority") ?? "normal",
                    Status = ReadString(item, "status") ?? "open",
                    Count = ReadLong(item, "count", "occurrences", "total_count"),
                    AffectedUsersCount = ReadLong(item, "affected_users_count", "affected_users"),
                    FirstSeen = ReadDate(item, "first_seen", "created_at"),
                    LastSeen = ReadDate(item, "last_seen", "updated_at")
                });
            }
            return result;
        }

        internal async Task<List<DeveloperTelemetryDataRow>> GetRecentTelemetryAsync(
            string softwareId,
            int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            string path = "telemetry/data/?software=" + Uri.EscapeDataString(softwareId ?? string.Empty) +
                          "&page=1&page_size=" + Math.Clamp(pageSize, 1, 100)
                              .ToString(CultureInfo.InvariantCulture);
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    path,
                    cancellationToken)
                .ConfigureAwait(false);
            var result = new List<DeveloperTelemetryDataRow>();
            foreach (JsonElement item in EnumerateItems(document.RootElement))
            {
                string content = item.TryGetProperty("content", out JsonElement contentElement)
                    ? contentElement.GetRawText()
                    : string.Empty;
                if (content.Length > 140)
                    content = content.Substring(0, 140) + "…";
                result.Add(new DeveloperTelemetryDataRow
                {
                    Id = ReadString(item, "id"),
                    DataType = ReadString(item, "data_type") ?? string.Empty,
                    Version = ReadString(item, "version") ?? string.Empty,
                    Environment = ReadString(item, "environment") ?? string.Empty,
                    DeviceId = ReadString(item, "device_id") ?? string.Empty,
                    Timestamp = ReadDate(item, "timestamp", "created_at"),
                    ContentPreview = content
                });
            }
            return result;
        }

        internal async Task<List<DeveloperAnnouncement>> GetPublishedAnnouncementsAsync(
            string announcementToken,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(announcementToken))
                return new List<DeveloperAnnouncement>();
            string url = _baseUrl + "/announcement/client/announcements/?token=" +
                         Uri.EscapeDataString(announcementToken.Trim());
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new DeveloperPlatformException(
                    "Announcement API HTTP " + (int)response.StatusCode + ": " + Shorten(text));
            }
            using JsonDocument document = JsonDocument.Parse(text);
            var result = new List<DeveloperAnnouncement>();
            foreach (JsonElement item in EnumerateItems(document.RootElement))
            {
                string type = ReadString(item, "announcement_type", "type") ?? "notice";
                string level = ReadString(item, "level") ?? "normal";
                result.Add(new DeveloperAnnouncement
                {
                    Id = ReadString(item, "id") ?? string.Empty,
                    Software = ReadString(item, "software") ?? string.Empty,
                    SoftwareName = ReadString(item, "software_name") ?? string.Empty,
                    AnnouncementType = type,
                    Level = level,
                    Title = ReadLocalizedText(item, "title"),
                    Content = ReadLocalizedText(item, "content"),
                    ActionUrl = ReadString(item, "actionUrl", "action_url") ?? string.Empty,
                    Status = ReadString(item, "status") ?? string.Empty,
                    Priority = (int)ReadLong(item, "priority"),
                    PublishedAt = ReadDate(item, "published_at"),
                    CreatedAt = ReadDate(item, "created_at")
                });
            }
            return result
                .OrderByDescending(item => item.Priority)
                .ThenByDescending(item => item.PublishedAt ?? item.CreatedAt ?? DateTimeOffset.MinValue)
                .ToList();
        }

        private async Task<JsonDocument> GetAuthenticatedDocumentAsync(
            string path,
            CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(AccessToken) && !string.IsNullOrWhiteSpace(RefreshToken))
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(AccessToken))
                throw new DeveloperPlatformException(
                    "Developer platform login is required.",
                    isAuthenticationFailure: true);

            HttpResponseMessage response = await SendAuthenticatedAsync(
                    HttpMethod.Get,
                    path,
                    jsonBody: null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Unauthorized &&
                !string.IsNullOrWhiteSpace(RefreshToken))
            {
                response.Dispose();
                await RefreshAsync(cancellationToken).ConfigureAwait(false);
                response = await SendAuthenticatedAsync(
                        HttpMethod.Get,
                        path,
                        jsonBody: null,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            using (response)
            {
                string text = await response.Content.ReadAsStringAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new DeveloperPlatformException(
                        "Developer platform session expired.",
                        isAuthenticationFailure: true);
                }
                if (!response.IsSuccessStatusCode)
                {
                    throw new DeveloperPlatformException(
                        "Developer platform API HTTP " + (int)response.StatusCode + ": " +
                        ExtractErrorMessage(text));
                }
                try
                {
                    return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
                }
                catch (JsonException ex)
                {
                    throw new DeveloperPlatformException(
                        "Developer platform returned invalid JSON: " + ex.Message);
                }
            }
        }

        private async Task<HttpResponseMessage> SendAuthenticatedAsync(
            HttpMethod method,
            string path,
            string jsonBody,
            CancellationToken cancellationToken)
        {
            using var request = new HttpRequestMessage(method, _baseUrl + "/" + path.TrimStart('/'));
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", AccessToken);
            if (jsonBody != null)
                request.Content = new StringContent(jsonBody, Encoding.UTF8, "application/json");
            return await _client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        internal async Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(RefreshToken))
                throw new DeveloperPlatformException(
                    "Developer platform refresh token is missing.",
                    isAuthenticationFailure: true);

            string body = JsonSerializer.Serialize(new Dictionary<string, string>
            {
                ["refresh"] = RefreshToken
            });
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                _baseUrl + "/accounts/token/refresh/")
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            };
            using HttpResponseMessage response = await _client.SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            string text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                throw new DeveloperPlatformException(
                    "Developer platform token refresh failed: HTTP " +
                    (int)response.StatusCode + " " + ExtractErrorMessage(text),
                    isAuthenticationFailure: true);
            }
            using JsonDocument document = JsonDocument.Parse(text);
            string access = ReadString(document.RootElement, "access", "access_token");
            string refresh = ReadString(document.RootElement, "refresh", "refresh_token");
            if (string.IsNullOrWhiteSpace(access))
                throw new DeveloperPlatformException(
                    "Developer platform refresh response has no access token.",
                    isAuthenticationFailure: true);
            AccessToken = access;
            if (!string.IsNullOrWhiteSpace(refresh))
                RefreshToken = refresh;
        }

        private static List<TelemetryDistributionItem> ParseDistribution(
            JsonElement root,
            string propertyName,
            string preferredLabelName)
        {
            if (!root.TryGetProperty(propertyName, out JsonElement distribution))
                return new List<TelemetryDistributionItem>();

            var raw = new List<(string label, double value, string display)>();
            if (distribution.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in distribution.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        string label = ReadString(
                            item,
                            preferredLabelName,
                            "label",
                            "name",
                            "version",
                            "environment",
                            "os",
                            "os_name") ?? "—";
                        double value = ReadDouble(
                            item,
                            "count",
                            "value",
                            "devices",
                            "total",
                            "percentage");
                        raw.Add((label, value, FormatNumber(value)));
                    }
                    else
                    {
                        string label = item.ToString();
                        raw.Add((label, 1, "1"));
                    }
                }
            }
            else if (distribution.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty property in distribution.EnumerateObject())
                {
                    double value = property.Value.ValueKind == JsonValueKind.Number &&
                                   property.Value.TryGetDouble(out double number)
                        ? number
                        : 0;
                    raw.Add((property.Name, value, FormatNumber(value)));
                }
            }

            double total = raw.Sum(item => Math.Max(0, item.value));
            return raw
                .OrderByDescending(item => item.value)
                .Select(item => new TelemetryDistributionItem
                {
                    Label = item.label,
                    ValueText = item.display,
                    NumericValue = item.value,
                    SharePercent = total > 0 ? Math.Clamp(item.value / total * 100d, 0, 100) : 0
                })
                .ToList();
        }

        private static IEnumerable<JsonElement> EnumerateItems(JsonElement root)
        {
            if (root.ValueKind == JsonValueKind.Array)
                return root.EnumerateArray();
            if (root.ValueKind == JsonValueKind.Object)
            {
                foreach (string propertyName in new[] { "results", "items", "data", "announcements" })
                {
                    if (root.TryGetProperty(propertyName, out JsonElement array) &&
                        array.ValueKind == JsonValueKind.Array)
                    {
                        return array.EnumerateArray();
                    }
                }
                return new[] { root };
            }
            return Array.Empty<JsonElement>();
        }

        private static string ReadLocalizedText(JsonElement item, string propertyName)
        {
            if (!item.TryGetProperty(propertyName, out JsonElement value))
                return string.Empty;
            if (value.ValueKind == JsonValueKind.String)
                return value.GetString() ?? string.Empty;
            if (value.ValueKind == JsonValueKind.Object)
            {
                string culture = CultureInfo.CurrentUICulture.Name;
                string language = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName;
                foreach (string key in new[] { culture, language, "zh-CN", "zh", "en-US", "en" })
                {
                    if (value.TryGetProperty(key, out JsonElement localized) &&
                        localized.ValueKind == JsonValueKind.String)
                    {
                        return localized.GetString() ?? string.Empty;
                    }
                }
                foreach (JsonProperty property in value.EnumerateObject())
                {
                    if (property.Value.ValueKind == JsonValueKind.String)
                        return property.Value.GetString() ?? string.Empty;
                }
            }
            return value.ToString();
        }

        private static string ReadString(JsonElement item, params string[] names)
        {
            foreach (string name in names)
            {
                if (!item.TryGetProperty(name, out JsonElement value))
                    continue;
                if (value.ValueKind == JsonValueKind.String)
                    return value.GetString();
                if (value.ValueKind == JsonValueKind.Number ||
                    value.ValueKind == JsonValueKind.True ||
                    value.ValueKind == JsonValueKind.False)
                {
                    return value.ToString();
                }
            }
            return null;
        }

        private static long ReadLong(JsonElement item, params string[] names)
        {
            foreach (string name in names)
            {
                if (!item.TryGetProperty(name, out JsonElement value))
                    continue;
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out long number))
                    return number;
                if (value.ValueKind == JsonValueKind.String &&
                    long.TryParse(value.GetString(), out number))
                {
                    return number;
                }
            }
            return 0;
        }

        private static double ReadDouble(JsonElement item, params string[] names)
        {
            foreach (string name in names)
            {
                if (!item.TryGetProperty(name, out JsonElement value))
                    continue;
                if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
                    return number;
                if (value.ValueKind == JsonValueKind.String &&
                    double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number))
                {
                    return number;
                }
            }
            return 0;
        }

        private static DateTimeOffset? ReadDate(JsonElement item, params string[] names)
        {
            string text = ReadString(item, names);
            if (!string.IsNullOrWhiteSpace(text) &&
                DateTimeOffset.TryParse(
                    text,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal,
                    out DateTimeOffset value))
            {
                return value;
            }
            return null;
        }

        private static string FormatNumber(double value)
        {
            return Math.Abs(value - Math.Round(value)) < 0.001
                ? ((long)Math.Round(value)).ToString("N0", CultureInfo.InvariantCulture)
                : value.ToString("F1", CultureInfo.InvariantCulture);
        }

        private static string ExtractErrorMessage(string body)
        {
            if (string.IsNullOrWhiteSpace(body))
                return "empty response";
            try
            {
                using JsonDocument document = JsonDocument.Parse(body);
                string detail = ReadString(document.RootElement, "detail", "error", "message");
                if (!string.IsNullOrWhiteSpace(detail))
                    return detail;
            }
            catch
            {
                // Fall through to the shortened raw response.
            }
            return Shorten(body);
        }

        private static string Shorten(string text)
        {
            text = (text ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return text.Length <= 240 ? text : text.Substring(0, 240) + "…";
        }

        private static string NormalizeBaseUrl(string value)
        {
            string baseUrl = string.IsNullOrWhiteSpace(value)
                ? "https://dev-api.dy.ci/api"
                : value.Trim();
            return baseUrl.TrimEnd('/');
        }
    }
}
