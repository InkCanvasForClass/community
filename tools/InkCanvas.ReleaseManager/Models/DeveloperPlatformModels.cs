using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace InkCanvas.ReleaseManager.Models
{
    internal sealed class DeveloperPlatformSession
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; } = string.Empty;

        [JsonPropertyName("refresh_token")]
        public string RefreshToken { get; set; } = string.Empty;
    }

    internal sealed class DeveloperPlatformUser
    {
        public string Id { get; set; } = string.Empty;
        public string Username { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Email { get; set; } = string.Empty;

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrWhiteSpace(Name))
                    return Name;
                if (!string.IsNullOrWhiteSpace(Username))
                    return Username;
                return Email;
            }
        }
    }

    internal sealed class DeveloperPlatformSoftware
    {
        public string Id { get; set; } = string.Empty;
        public string Name { get; set; } = string.Empty;
        public string Role { get; set; } = string.Empty;
    }

    internal sealed class TelemetryDistributionItem
    {
        public string Label { get; set; } = string.Empty;
        public string ValueText { get; set; } = string.Empty;
        public string SecondaryText { get; set; } = string.Empty;
        public double NumericValue { get; set; }
        public long UniqueDeviceCount { get; set; }
        public bool HasUniqueDeviceData { get; set; }
        public double SharePercent { get; set; }
        public string SortVersion { get; set; } = string.Empty;
        public string Channel { get; set; } = "stable";
    }

    internal sealed class DeveloperTelemetryStats
    {
        public long TotalCount { get; set; }
        public long UniqueDevices { get; set; }
        public DateTimeOffset? ActivityWindowStart { get; set; }
        public List<TelemetryDistributionItem> VersionDistribution { get; set; } =
            new List<TelemetryDistributionItem>();
        public List<TelemetryDistributionItem> ChannelDistribution { get; set; } =
            new List<TelemetryDistributionItem>();
        public int ChannelSwitcherCount { get; set; }
        public List<TelemetryDistributionItem> ChannelTransitions { get; set; } =
            new List<TelemetryDistributionItem>();
        public List<TelemetryDistributionItem> EnvironmentDistribution { get; set; } =
            new List<TelemetryDistributionItem>();
        public List<TelemetryDistributionItem> OsDistribution { get; set; } =
            new List<TelemetryDistributionItem>();
    }

    internal sealed class DeveloperTelemetryTraceRecord
    {
        public string Version { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string OperatingSystem { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
    }

    internal sealed class DeveloperTelemetryIssue
    {
        public string Id { get; set; } = string.Empty;
        public string Title { get; set; } = string.Empty;
        public string Fingerprint { get; set; } = string.Empty;
        public string Priority { get; set; } = "normal";
        public string Status { get; set; } = "open";
        public long Count { get; set; }
        public long AffectedUsersCount { get; set; }
        public DateTimeOffset? FirstSeen { get; set; }
        public DateTimeOffset? LastSeen { get; set; }
        public string SampleContent { get; set; } = string.Empty;
    }

    internal sealed class DeveloperTelemetryDataRow
    {
        public string Id { get; set; } = string.Empty;
        public string DataType { get; set; } = string.Empty;
        public string Version { get; set; } = string.Empty;
        public string Environment { get; set; } = string.Empty;
        public string DeviceId { get; set; } = string.Empty;
        public string OperatingSystem { get; set; } = string.Empty;
        public string Channel { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public string Content { get; set; } = string.Empty;
        public string ContentPreview { get; set; } = string.Empty;
    }

    internal sealed class DeveloperTelemetryDataBatch
    {
        public List<DeveloperTelemetryDataRow> Items { get; set; } =
            new List<DeveloperTelemetryDataRow>();
        public long TotalCount { get; set; }
        public int? NextPage { get; set; }
    }

    internal sealed class DeveloperAnnouncement
    {
        public string Id { get; set; } = string.Empty;
        public string Software { get; set; } = string.Empty;
        public string SoftwareName { get; set; } = string.Empty;
        public string AnnouncementType { get; set; } = "notice";
        public string Level { get; set; } = "normal";
        public string Title { get; set; } = string.Empty;
        public string Content { get; set; } = string.Empty;
        public string ActionUrl { get; set; } = string.Empty;
        public string Status { get; set; } = string.Empty;
        public int Priority { get; set; }
        public DateTimeOffset? PublishedAt { get; set; }
        public DateTimeOffset? CreatedAt { get; set; }
    }
}
