using System;
using System.Globalization;
using System.Linq;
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
            Title = string.IsNullOrWhiteSpace(issue.Title) ? "#" + Id : issue.Title;
            Priority = issue.Priority ?? "normal";
            Status = issue.Status ?? "open";
            Count = issue.Count;
            AffectedUsersCount = issue.AffectedUsersCount;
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
        public string Priority { get; }
        public string Status { get; }
        public long Count { get; }
        public long AffectedUsersCount { get; }
        public string CountText { get; }
        public string AffectedText { get; }
        public string LastSeenDisplay { get; }
        public string PriorityTone { get; }
        public string StatusTone { get; }
    }

    internal sealed class TelemetryDataRowViewModel
    {
        internal TelemetryDataRowViewModel(
            DeveloperTelemetryDataRow row,
            string versionOverride = null)
        {
            DataType = row.DataType ?? string.Empty;
            Version = string.IsNullOrWhiteSpace(versionOverride)
                ? row.Version ?? string.Empty
                : versionOverride;
            Environment = row.Environment ?? string.Empty;
            DeviceId = row.DeviceId ?? string.Empty;
            ContentPreview = row.ContentPreview ?? string.Empty;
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

        public string DataType { get; }
        public string Version { get; }
        public string Environment { get; }
        public string DeviceId { get; }
        public string ContentPreview { get; }
        public string TimestampText { get; }
        public string DataTypeTone { get; }
        public string MetaText =>
            string.Join(
                " · ",
                new[] { Version, Environment, DeviceId }
                    .Where(value => !string.IsNullOrWhiteSpace(value)));
    }
}
