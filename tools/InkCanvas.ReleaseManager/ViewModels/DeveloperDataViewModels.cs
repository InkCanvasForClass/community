using System;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed class AnnouncementRowViewModel
    {
        internal AnnouncementRowViewModel(DeveloperAnnouncement announcement)
        {
            Id = announcement.Id ?? string.Empty;
            Title = announcement.Title ?? string.Empty;
            Content = announcement.Content ?? string.Empty;
            ActionUrl = announcement.ActionUrl ?? string.Empty;
            AnnouncementType = announcement.AnnouncementType ?? "notice";
            SoftwareName = announcement.SoftwareName ?? string.Empty;
            DateTimeOffset? displayTime = announcement.PublishedAt ?? announcement.CreatedAt;
            PublishedText = displayTime.HasValue
                ? displayTime.Value.ToLocalTime().ToString(
                    "yyyy-MM-dd HH:mm",
                    CultureInfo.InvariantCulture)
                : "—";
            (TypeLabel, TypeTone) = ResolveType(AnnouncementType);
            MetaText = string.IsNullOrWhiteSpace(SoftwareName)
                ? PublishedText
                : Loc.Format("Announcements_MetaWithSource", PublishedText, SoftwareName);
        }

        public string Id { get; }
        public string Title { get; }
        public string Content { get; }
        public string ActionUrl { get; }
        public string AnnouncementType { get; }
        public string SoftwareName { get; }
        public string PublishedText { get; }
        public string TypeLabel { get; }
        public string TypeTone { get; }
        public string MetaText { get; }

        private static (string label, string tone) ResolveType(string type)
        {
            return (type ?? string.Empty).ToLowerInvariant() switch
            {
                "urgent" => (Loc.Get("AnnouncementType_Urgent"), "danger"),
                "important" or "operation" =>
                    (Loc.Get("AnnouncementType_Important"), "warning"),
                "update" => (Loc.Get("AnnouncementType_Update"), "accent"),
                "reminder" => (Loc.Get("AnnouncementType_Reminder"), "info"),
                _ => (Loc.Get("AnnouncementType_Notice"), "neutral")
            };
        }
    }

    internal sealed class TelemetryIssueRowViewModel
    {
        internal TelemetryIssueRowViewModel(DeveloperTelemetryIssue issue)
        {
            Id = issue.Id ?? string.Empty;
            string rawTitle = string.IsNullOrWhiteSpace(issue.Title)
                ? "#" + Id
                : issue.Title;
            Title = BuildDisplayTitle(rawTitle, issue.SampleContent);
            Fingerprint = issue.Fingerprint ?? string.Empty;
            Priority = issue.Priority ?? "normal";
            Status = issue.Status ?? "open";
            Count = issue.Count;
            AffectedUsersCount = issue.AffectedUsersCount;
            SampleContentText = string.IsNullOrWhiteSpace(issue.SampleContent)
                ? string.Empty
                : TelemetryDataRowViewModel.FormatDetailContent(issue.SampleContent);
            FullDetailsText = string.IsNullOrWhiteSpace(SampleContentText)
                ? Title
                : SampleContentText;
            var lastSeenTime = issue.LastSeen ?? issue.FirstSeen;
            string lastSeenText = lastSeenTime.HasValue
                ? lastSeenTime.Value.ToLocalTime().ToString(
                    "MM-dd HH:mm",
                    CultureInfo.InvariantCulture)
                : "—";
            CountText = Loc.Format("Telemetry_IssueCount", Count);
            AffectedText = Loc.Format("Telemetry_AffectedUsers", AffectedUsersCount);
            LastSeenDisplay = Loc.Format("Telemetry_LastSeen", lastSeenText);
            PriorityTone = string.Equals(Priority, "critical", StringComparison.OrdinalIgnoreCase)
                ? "danger"
                : string.Equals(Priority, "high", StringComparison.OrdinalIgnoreCase)
                    ? "warning"
                    : "info";
            StatusTone = string.Equals(Status, "open", StringComparison.OrdinalIgnoreCase)
                ? "danger"
                : string.Equals(Status, "resolving", StringComparison.OrdinalIgnoreCase)
                    ? "warning"
                    : "neutral2";
        }

        public string Id { get; }
        public string Title { get; }
        public string Fingerprint { get; }
        public string Priority { get; }
        public string Status { get; }
        public long Count { get; }
        public long AffectedUsersCount { get; }
        public string SampleContentText { get; }
        public string FullDetailsText { get; }
        public string CountText { get; }
        public string AffectedText { get; }
        public string LastSeenDisplay { get; }
        public string PriorityTone { get; }
        public string StatusTone { get; }

        private static string BuildDisplayTitle(string title, string sampleContent)
        {
            if (string.IsNullOrWhiteSpace(title) ||
                !title.TrimStart().StartsWith("{", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(sampleContent))
            {
                return title;
            }
            try
            {
                using JsonDocument document = JsonDocument.Parse(sampleContent);
                JsonElement root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("crash_file", out JsonElement crashFile) &&
                    crashFile.ValueKind == JsonValueKind.Object)
                {
                    string fileName = crashFile.TryGetProperty(
                            "file_name",
                            out JsonElement fileNameElement) &&
                        fileNameElement.ValueKind == JsonValueKind.String
                            ? fileNameElement.GetString()
                            : string.Empty;
                    return string.IsNullOrWhiteSpace(fileName)
                        ? Loc.Get("Telemetry_IssueCrashTitle")
                        : Loc.Format("Telemetry_IssueCrashFileTitle", fileName);
                }
                if (root.ValueKind == JsonValueKind.Object &&
                    root.TryGetProperty("has_runtime_log", out JsonElement runtimeLog) &&
                    runtimeLog.ValueKind == JsonValueKind.True)
                {
                    return Loc.Get("Telemetry_IssueRuntimeLogTitle");
                }
            }
            catch (JsonException)
            {
                // Fall back to the server-provided title.
            }
            return title;
        }
    }

    internal sealed class TelemetryFilterOption
    {
        internal TelemetryFilterOption(string value, string label)
        {
            Value = value ?? string.Empty;
            Label = label ?? string.Empty;
        }

        public string Value { get; }
        public string Label { get; }
    }

    internal sealed class TelemetryDataRowViewModel
    {
        private const int PreviewLength = 180;
        private static readonly JsonSerializerOptions PrettyJsonOptions =
            new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            };
        private string _fullContent = string.Empty;
        private readonly Func<string> _fullContentLoader;

        internal TelemetryDataRowViewModel(
            DeveloperTelemetryDataRow row,
            string versionOverride = null,
            Func<string> fullContentLoader = null,
            string cachedPreview = null,
            bool? cachedHasDetails = null)
        {
            _fullContentLoader = fullContentLoader;
            Id = row.Id ?? string.Empty;
            DataType = row.DataType ?? string.Empty;
            RawVersion = row.Version ?? string.Empty;
            Version = string.IsNullOrWhiteSpace(versionOverride)
                ? row.Version ?? string.Empty
                : versionOverride;
            Environment = row.Environment ?? string.Empty;
            DeviceId = row.DeviceId ?? string.Empty;
            OperatingSystem = row.OperatingSystem ?? string.Empty;
            Timestamp = row.Timestamp;
            if (!string.IsNullOrWhiteSpace(row.Content))
            {
                _fullContent = FormatDetailContent(row.Content);
                ContentPreview = BuildPreview(row.Content, out bool hasDetails);
                HasDetails = hasDetails;
            }
            else if (!string.IsNullOrWhiteSpace(cachedPreview))
            {
                ContentPreview = cachedPreview;
                HasDetails = cachedHasDetails ??
                             cachedPreview.EndsWith("…", StringComparison.Ordinal);
            }
            else
            {
                ContentPreview = BuildPreview(
                    row.ContentPreview ?? string.Empty,
                    out bool hasDetails);
                HasDetails = hasDetails;
            }
            TimestampText = row.Timestamp.HasValue
                ? row.Timestamp.Value.ToLocalTime().ToString(
                    "MM-dd HH:mm:ss",
                    CultureInfo.InvariantCulture)
                : "—";
            DataTypeTone = DataType.ToLowerInvariant() switch
            {
                "trace" => "info",
                "metric" => "success",
                _ => "neutral2"
            };
        }

        public string Id { get; }
        public string DataType { get; }
        public string RawVersion { get; }
        public string Version { get; }
        public string Environment { get; }
        public string DeviceId { get; }
        public string OperatingSystem { get; }
        public DateTimeOffset? Timestamp { get; }
        public string FullContent => _fullContent ?? string.Empty;
        public string ContentPreview { get; }
        public bool HasDetails { get; }
        public string TimestampText { get; }
        public string DataTypeTone { get; }
        public string MetaText =>
            string.Join(
                " · ",
                new[] { Version, Environment, OperatingSystem, DeviceId }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));

        internal string GetFullContent()
        {
            if (!string.IsNullOrWhiteSpace(_fullContent))
                return _fullContent;
            if (_fullContentLoader != null)
                _fullContent = FormatDetailContent(_fullContentLoader());
            return _fullContent ?? string.Empty;
        }

        internal static string BuildPreview(string content, out bool hasDetails)
        {
            string compact = CollapseWhitespace(content);
            hasDetails = compact.Length > PreviewLength;
            return hasDetails
                ? compact.Substring(0, PreviewLength - 1) + "…"
                : compact;
        }

        internal static string FormatDetailContent(string content)
        {
            string value = (content ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(value))
                return "—";
            try
            {
                using JsonDocument document = JsonDocument.Parse(value);
                string pretty = JsonSerializer.Serialize(
                    document.RootElement,
                    PrettyJsonOptions);
                return DecodeStringEscapesForDisplay(pretty);
            }
            catch (JsonException)
            {
                return value;
            }
        }

        private static string DecodeStringEscapesForDisplay(string json)
        {
            var builder = new StringBuilder(json.Length);
            bool inString = false;
            for (int index = 0; index < json.Length; index++)
            {
                char character = json[index];
                if (!inString)
                {
                    builder.Append(character);
                    if (character == '"')
                        inString = true;
                    continue;
                }
                if (character == '"')
                {
                    builder.Append(character);
                    inString = false;
                    continue;
                }
                if (character != '\\' || index + 1 >= json.Length)
                {
                    builder.Append(character);
                    continue;
                }

                char escaped = json[++index];
                switch (escaped)
                {
                    case 'r':
                        if (index + 2 < json.Length &&
                            json[index + 1] == '\\' &&
                            json[index + 2] == 'n')
                        {
                            index += 2;
                        }
                        AppendReadableLineBreak(builder);
                        break;
                    case 'n':
                        AppendReadableLineBreak(builder);
                        break;
                    case 't':
                        builder.Append('\t');
                        break;
                    case '"':
                        builder.Append('"');
                        break;
                    case '\\':
                        builder.Append('\\');
                        break;
                    case 'b':
                        builder.Append('\b');
                        break;
                    case 'f':
                        builder.Append('\f');
                        break;
                    case 'u':
                        if (index + 4 < json.Length &&
                            ushort.TryParse(
                                json.Substring(index + 1, 4),
                                NumberStyles.HexNumber,
                                CultureInfo.InvariantCulture,
                                out ushort codePoint))
                        {
                            builder.Append((char)codePoint);
                            index += 4;
                        }
                        else
                        {
                            builder.Append("\\u");
                        }
                        break;
                    default:
                        builder.Append('\\');
                        builder.Append(escaped);
                        break;
                }
            }
            return builder.ToString();
        }

        private static void AppendReadableLineBreak(StringBuilder builder)
        {
            int lineStart = builder.Length - 1;
            while (lineStart >= 0 && builder[lineStart] != '\n')
                lineStart--;
            int indent = 0;
            for (int index = lineStart + 1;
                 index < builder.Length && builder[index] == ' ';
                 index++)
            {
                indent++;
            }
            builder.Append('\n');
            for (int index = 0; index < indent; index++)
                builder.Append(' ');
        }

        private static string CollapseWhitespace(string content)
        {
            string value = (content ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(value))
                return string.Empty;
            var builder = new StringBuilder(value.Length);
            bool pendingSpace = false;
            foreach (char character in value)
            {
                if (char.IsWhiteSpace(character))
                {
                    pendingSpace = builder.Length > 0;
                    continue;
                }
                if (pendingSpace)
                {
                    builder.Append(' ');
                    pendingSpace = false;
                }
                builder.Append(character);
            }
            return builder.ToString();
        }
    }
}
