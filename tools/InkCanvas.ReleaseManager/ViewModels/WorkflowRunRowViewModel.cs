using System;
using System.Globalization;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed class WorkflowRunRowViewModel
    {
        internal WorkflowRunRowViewModel(GitHubWorkflowRun run)
        {
            Id = run.Id;
            RunNumber = run.RunNumber;
            Title = string.IsNullOrWhiteSpace(run.DisplayTitle)
                ? run.Name ?? string.Empty
                : run.DisplayTitle;
            Event = run.Event ?? string.Empty;
            Branch = run.HeadBranch ?? string.Empty;
            HeadSha = run.HeadSha ?? string.Empty;
            ShortSha = HeadSha.Length > 7 ? HeadSha.Substring(0, 7) : HeadSha;
            Status = run.Status ?? string.Empty;
            Conclusion = run.Conclusion ?? string.Empty;
            CreatedAt = run.CreatedAt;
            UpdatedAt = run.UpdatedAt;
            HtmlUrl = run.HtmlUrl;
            CreatedText = CreatedAt.HasValue
                ? CreatedAt.Value.ToLocalTime().ToString("MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "—";
            DurationText = FormatDuration(CreatedAt, UpdatedAt);
            MetaText = Loc.Format(
                "WorkflowRun_Meta",
                RunNumber,
                Event,
                Branch,
                ShortSha);
            (StatusLabel, StatusTone) = ResolveStatus(Status, Conclusion);
        }

        public long Id { get; }
        public int RunNumber { get; }
        public string Title { get; }
        public string Event { get; }
        public string Branch { get; }
        public string HeadSha { get; }
        public string ShortSha { get; }
        public string Status { get; }
        public string Conclusion { get; }
        public DateTimeOffset? CreatedAt { get; }
        public DateTimeOffset? UpdatedAt { get; }
        public string HtmlUrl { get; }
        public string CreatedText { get; }
        public string DurationText { get; }
        public string MetaText { get; }
        public string StatusLabel { get; }
        public string StatusTone { get; }

        private static (string label, string tone) ResolveStatus(string status, string conclusion)
        {
            string normalizedStatus = (status ?? string.Empty).ToLowerInvariant();
            string normalizedConclusion = (conclusion ?? string.Empty).ToLowerInvariant();
            if (normalizedStatus != "completed")
            {
                if (normalizedStatus == "queued" || normalizedStatus == "waiting" ||
                    normalizedStatus == "pending")
                    return (Loc.Get("WorkflowStatus_Queued"), "queued");
                return (Loc.Get("WorkflowStatus_Running"), "in_progress");
            }

            return normalizedConclusion switch
            {
                "success" => (Loc.Get("WorkflowStatus_Success"), "success"),
                "failure" or "timed_out" or "startup_failure" =>
                    (Loc.Get("WorkflowStatus_Failure"), "danger"),
                "cancelled" => (Loc.Get("WorkflowStatus_Cancelled"), "cancelled"),
                "skipped" => (Loc.Get("WorkflowStatus_Skipped"), "skipped"),
                _ => (Loc.Get("WorkflowStatus_Completed"), "neutral")
            };
        }

        private static string FormatDuration(DateTimeOffset? started, DateTimeOffset? updated)
        {
            if (!started.HasValue || !updated.HasValue)
                return "—";
            TimeSpan duration = updated.Value - started.Value;
            if (duration < TimeSpan.Zero)
                duration = TimeSpan.Zero;
            if (duration.TotalMinutes >= 1)
            {
                return Loc.Format(
                    "WorkflowRun_DurationMinutes",
                    (int)duration.TotalMinutes,
                    duration.Seconds);
            }
            return Loc.Format("WorkflowRun_DurationSeconds", (int)duration.TotalSeconds);
        }
    }
}
