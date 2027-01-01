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
            string version = null,
            string dataType = null,
            CancellationToken cancellationToken = default)
        {
            var query = new List<string>
            {
                "software=" + Uri.EscapeDataString(softwareId ?? string.Empty)
            };
            if (!string.IsNullOrWhiteSpace(version))
                query.Add("version=" + Uri.EscapeDataString(version.Trim()));
            if (!string.IsNullOrWhiteSpace(dataType))
                query.Add("data_type=" + Uri.EscapeDataString(dataType.Trim()));
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    "telemetry/data/stats/?" + string.Join("&", query),
                    cancellationToken)
                .ConfigureAwait(false);
            JsonElement root = document.RootElement;
            List<TelemetryDistributionItem> osDistribution =
                ParseDistribution(root, "os_distribution", "os");
            if (osDistribution.Count == 0)
                osDistribution = ParseCustomMetricDistribution(root, 11);
            return new DeveloperTelemetryStats
            {
                TotalCount = ReadLong(root, "total_count", "count"),
                UniqueDevices = ReadLong(root, "unique_devices", "device_count"),
                ActivityWindowStart = ParseActivityWindowStart(root),
                VersionDistribution = ParseDistribution(root, "version_distribution", "version"),
                ChannelDistribution = ParseCustomMetricDistribution(root, 12),
                EnvironmentDistribution = ParseDistribution(
                    root,
                    "environment_distribution",
                    "environment"),
                OsDistribution = osDistribution
            };
        }

        private static DateTimeOffset? ParseActivityWindowStart(JsonElement root)
        {
            if (!root.TryGetProperty("daily_activity", out JsonElement activity) ||
                activity.ValueKind != JsonValueKind.Array)
            {
                return null;
            }
            DateTimeOffset? earliest = null;
            foreach (JsonElement item in activity.EnumerateArray())
            {
                if (ReadLong(item, "count", "value") <= 0)
                    continue;
                DateTimeOffset? day = ReadDate(item, "day", "date");
                if (!day.HasValue)
                    continue;
                if (!earliest.HasValue || day.Value < earliest.Value)
                    earliest = day.Value;
            }
            return earliest;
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
                    Fingerprint = ReadString(item, "fingerprint") ?? string.Empty,
                    Priority = ReadString(item, "priority") ?? "normal",
                    Status = ReadString(item, "status") ?? "open",
                    Count = ReadLong(item, "count", "occurrences", "total_count"),
                    AffectedUsersCount = ReadLong(item, "affected_users_count", "affected_users"),
                    FirstSeen = ReadDate(item, "first_seen", "created_at"),
                    LastSeen = ReadDate(item, "last_seen", "updated_at"),
                    SampleContent = ReadJsonText(item, "sample_content")
                });
            }
            return result;
        }

        internal async Task<List<DeveloperTelemetryDataRow>> GetRecentTelemetryAsync(
            string softwareId,
            int pageSize = 20,
            CancellationToken cancellationToken = default)
        {
            DeveloperTelemetryDataBatch batch = await GetRecentTelemetryBatchAsync(
                    softwareId,
                    pageSize,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            return batch.Items;
        }

        internal async Task<DeveloperTelemetryDataBatch> GetRecentTelemetryBatchAsync(
            string softwareId,
            int limit = 500,
            int startPage = 1,
            string dataType = null,
            string version = null,
            string environment = null,
            string search = null,
            CancellationToken cancellationToken = default)
        {
            int requestedCount = Math.Clamp(limit, 1, 500);
            var batch = new DeveloperTelemetryDataBatch();
            int page = Math.Max(1, startPage);
            int? nextPage = null;
            while (batch.Items.Count < requestedCount)
            {
                int currentPageSize = Math.Min(100, requestedCount - batch.Items.Count);
                var query = new List<string>
                {
                    "software=" + Uri.EscapeDataString(softwareId ?? string.Empty),
                    "page=" + page.ToString(CultureInfo.InvariantCulture),
                    "page_size=" + currentPageSize.ToString(CultureInfo.InvariantCulture)
                };
                if (!string.IsNullOrWhiteSpace(dataType))
                    query.Add("data_type=" + Uri.EscapeDataString(dataType.Trim()));
                if (!string.IsNullOrWhiteSpace(version))
                    query.Add("version=" + Uri.EscapeDataString(version.Trim()));
                if (!string.IsNullOrWhiteSpace(environment))
                    query.Add("environment=" + Uri.EscapeDataString(environment.Trim()));
                if (!string.IsNullOrWhiteSpace(search))
                    query.Add("search=" + Uri.EscapeDataString(search.Trim()));
                using JsonDocument document = await GetAuthenticatedDocumentAsync(
                        "telemetry/data/?" + string.Join("&", query),
                        cancellationToken)
                    .ConfigureAwait(false);
                JsonElement root = document.RootElement;
                if (page == Math.Max(1, startPage))
                    batch.TotalCount = ReadLong(root, "count", "total_count");

                bool? serverHasNext = null;
                if (root.TryGetProperty("next", out JsonElement nextElement))
                {
                    serverHasNext = nextElement.ValueKind == JsonValueKind.String &&
                                   !string.IsNullOrWhiteSpace(nextElement.GetString());
                }

                int added = 0;
                foreach (JsonElement item in EnumerateItems(root))
                {
                    added++;
                    batch.Items.Add(ParseTelemetryDataRow(item));
                }
                bool hasNext = serverHasNext.HasValue
                    ? serverHasNext.Value
                    : added >= currentPageSize &&
                      (batch.TotalCount <= 0 ||
                       (long)(page - 1) * currentPageSize + added < batch.TotalCount);
                if (!hasNext || added < currentPageSize)
                {
                    nextPage = null;
                    break;
                }
                page++;
                nextPage = page;
            }
            if (nextPage.HasValue &&
                startPage <= 1 &&
                batch.TotalCount > 0 &&
                batch.Items.Count >= batch.TotalCount)
            {
                nextPage = null;
            }
            batch.NextPage = nextPage;
            return batch;
        }

        internal async Task<List<DeveloperTelemetryDataRow>> GetTelemetryIssueLogsAsync(
            string issueId,
            CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(issueId))
                return new List<DeveloperTelemetryDataRow>();
            using JsonDocument document = await GetAuthenticatedDocumentAsync(
                    "telemetry/issues/" + Uri.EscapeDataString(issueId.Trim()) + "/logs/",
                    cancellationToken)
                .ConfigureAwait(false);
            var result = new List<DeveloperTelemetryDataRow>();
            foreach (JsonElement item in EnumerateItems(document.RootElement))
                result.Add(ParseTelemetryDataRow(item));
            return result;
        }

        internal async Task<List<DeveloperTelemetryTraceRecord>> GetTelemetryTraceRecordsAsync(
            string softwareId,
            string version,
            int pageSize = 100,
            DateTimeOffset? cutoffUtc = null,
            CancellationToken cancellationToken = default)
        {
            string normalizedVersion = (version ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(normalizedVersion))
                return new List<DeveloperTelemetryTraceRecord>();

            int normalizedPageSize = Math.Clamp(pageSize, 1, 100);
            DateTimeOffset? normalizedCutoff = cutoffUtc?.ToUniversalTime();
            var result = new List<DeveloperTelemetryTraceRecord>();
            long reportedCount = 0;
            const int maxPages = 100;
            for (int page = 1; page <= maxPages; page++)
            {
                string path =
                    "telemetry/data/?software=" + Uri.EscapeDataString(softwareId ?? string.Empty) +
                    "&data_type=trace&version=" + Uri.EscapeDataString(normalizedVersion) +
                    "&page=" + page.ToString(CultureInfo.InvariantCulture) +
                    "&page_size=" + normalizedPageSize.ToString(CultureInfo.InvariantCulture);
                using JsonDocument document = await GetAuthenticatedDocumentAsync(
                        path,
                        cancellationToken)
                    .ConfigureAwait(false);
                JsonElement root = document.RootElement;
                if (page == 1)
                    reportedCount = ReadLong(root, "count", "total_count");

                int pageItems = 0;
                bool reachedCutoff = false;
                foreach (JsonElement item in EnumerateItems(root))
                {
                    pageItems++;
                    DateTimeOffset? timestamp = ReadDate(item, "timestamp", "created_at");
                    if (normalizedCutoff.HasValue &&
                        timestamp.HasValue &&
                        timestamp.Value.ToUniversalTime() < normalizedCutoff.Value)
                    {
                        reachedCutoff = true;
                        break;
                    }
                    string deviceId = ReadString(item, "device_id");
                    if (string.IsNullOrWhiteSpace(deviceId))
                        deviceId = ReadTelemetryContentString(item, "id", "device_id");
                    string operatingSystem =
                        ReadTelemetryContentString(item, "os", "os_name");
                    if (string.IsNullOrWhiteSpace(operatingSystem))
                        operatingSystem = ReadString(item, "os_name", "os");
                    result.Add(new DeveloperTelemetryTraceRecord
                    {
                        Version = ReadString(item, "version") ?? normalizedVersion,
                        Channel = ReadTelemetryContentString(
                            item,
                            "update_channel",
                            "channel") ?? string.Empty,
                        DeviceId = deviceId ?? string.Empty,
                        OperatingSystem = operatingSystem ?? string.Empty,
                        Timestamp = timestamp
                    });
                }

                if (reachedCutoff)
                    break;
                if (pageItems == 0 || pageItems < normalizedPageSize)
                    break;
                if (reportedCount > 0 &&
                    (long)page * normalizedPageSize >= reportedCount)
                {
                    break;
                }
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
            return ParseDistributionValue(distribution, preferredLabelName);
        }

        private static List<TelemetryDistributionItem> ParseCustomMetricDistribution(
            JsonElement root,
            long metricId)
        {
            if (!root.TryGetProperty("custom_metrics", out JsonElement metrics) ||
                metrics.ValueKind != JsonValueKind.Array)
            {
                return new List<TelemetryDistributionItem>();
            }
            foreach (JsonElement metric in metrics.EnumerateArray())
            {
                if (ReadLong(metric, "id") != metricId ||
                    !metric.TryGetProperty("value", out JsonElement values))
                {
                    continue;
                }
                return ParseDistributionValue(values, "value");
            }
            return new List<TelemetryDistributionItem>();
        }

        private static List<TelemetryDistributionItem> ParseDistributionValue(
            JsonElement distribution,
            params string[] preferredLabelNames)
        {
            var raw = new List<(string label, double value, string display)>();
            if (distribution.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in distribution.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.Object)
                    {
                        string label = ReadString(item, preferredLabelNames) ??
                                       ReadString(
                                           item,
                                           "label",
                                           "name",
                                           "version",
                                           "environment",
                                           "os",
                                           "os_name",
                                           "value") ??
                                       "—";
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

        private static DeveloperTelemetryDataRow ParseTelemetryDataRow(JsonElement item)
        {
            string content = ReadJsonText(item, "content");
            string deviceId = ReadString(item, "device_id");
            if (string.IsNullOrWhiteSpace(deviceId))
                deviceId = ReadTelemetryContentString(item, "id", "device_id");
            string operatingSystem = ReadTelemetryContentString(item, "os", "os_name");
            if (string.IsNullOrWhiteSpace(operatingSystem))
                operatingSystem = ReadString(item, "os_name", "os");
            return new DeveloperTelemetryDataRow
            {
                Id = ReadString(item, "id"),
                DataType = ReadString(item, "data_type") ?? string.Empty,
                Version = ReadString(item, "version") ?? string.Empty,
                Environment = ReadString(item, "environment") ?? string.Empty,
                DeviceId = deviceId ?? string.Empty,
                OperatingSystem = operatingSystem ?? string.Empty,
                Channel = ReadTelemetryContentString(
                    item,
                    "update_channel",
                    "channel") ?? string.Empty,
                Timestamp = ReadDate(item, "timestamp", "created_at"),
                Content = content,
                ContentPreview = content
            };
        }

        private static string ReadJsonText(JsonElement item, string propertyName)
        {
            if (!item.TryGetProperty(propertyName, out JsonElement value))
                return string.Empty;
            return value.ValueKind == JsonValueKind.String
                ? value.GetString() ?? string.Empty
                : value.GetRawText();
        }

        private static string ReadTelemetryContentString(
            JsonElement item,
            params string[] names)
        {
            if (!item.TryGetProperty("content", out JsonElement content))
                return null;
            if (content.ValueKind == JsonValueKind.Object)
                return ReadString(content, names);
            if (content.ValueKind != JsonValueKind.String)
                return null;

            string json = content.GetString();
            if (string.IsNullOrWhiteSpace(json))
                return null;
            try
            {
                using JsonDocument document = JsonDocument.Parse(json);
                return document.RootElement.ValueKind == JsonValueKind.Object
                    ? ReadString(document.RootElement, names)
                    : null;
            }
            catch (JsonException)
            {
                return null;
            }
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
