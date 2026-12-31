using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace InkCanvas.ReleaseManager.Models
{
    internal sealed class GitHubUser
    {
        [JsonPropertyName("login")]
        public string Login { get; set; } = string.Empty;

        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("avatar_url")]
        public string AvatarUrl { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }
    }

    internal sealed class GitHubRepository
    {
        [JsonPropertyName("full_name")]
        public string FullName { get; set; } = string.Empty;

        [JsonPropertyName("default_branch")]
        public string DefaultBranch { get; set; } = "main";

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }
    }

    internal sealed class GitHubRelease
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("tag_name")]
        public string TagName { get; set; } = string.Empty;

        [JsonPropertyName("target_commitish")]
        public string TargetCommitish { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("body")]
        public string Body { get; set; }

        [JsonPropertyName("draft")]
        public bool Draft { get; set; }

        [JsonPropertyName("prerelease")]
        public bool Prerelease { get; set; }

        [JsonPropertyName("created_at")]
        public DateTimeOffset? CreatedAt { get; set; }

        [JsonPropertyName("published_at")]
        public DateTimeOffset? PublishedAt { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }

        [JsonPropertyName("assets")]
        public List<GitHubReleaseAsset> Assets { get; set; } = new List<GitHubReleaseAsset>();
    }

    internal sealed class GitHubReleaseAsset
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("download_count")]
        public long DownloadCount { get; set; }

        [JsonPropertyName("content_type")]
        public string ContentType { get; set; }

        [JsonPropertyName("browser_download_url")]
        public string BrowserDownloadUrl { get; set; }

        [JsonPropertyName("digest")]
        public string Digest { get; set; }
    }

    internal sealed class GitHubTag
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("commit")]
        public GitHubTagCommit Commit { get; set; }
    }

    internal sealed class GitHubTagCommit
    {
        [JsonPropertyName("sha")]
        public string Sha { get; set; }
    }

    internal sealed class GitHubBranch
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [JsonPropertyName("commit")]
        public GitHubBranchCommit Commit { get; set; }
    }

    internal sealed class GitHubBranchCommit
    {
        [JsonPropertyName("sha")]
        public string Sha { get; set; }

        [JsonPropertyName("commit")]
        public GitHubCommitDetail Commit { get; set; }
    }

    internal sealed class GitHubCommitDetail
    {
        [JsonPropertyName("message")]
        public string Message { get; set; }
    }

    internal sealed class GitHubGitRef
    {
        [JsonPropertyName("ref")]
        public string Ref { get; set; }

        [JsonPropertyName("object")]
        public GitHubGitObject Object { get; set; }
    }

    internal sealed class GitHubGitObject
    {
        [JsonPropertyName("sha")]
        public string Sha { get; set; }

        [JsonPropertyName("type")]
        public string Type { get; set; }
    }

    internal sealed class GitHubContentFile
    {
        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("path")]
        public string Path { get; set; }

        [JsonPropertyName("sha")]
        public string Sha { get; set; }

        [JsonPropertyName("size")]
        public long Size { get; set; }

        [JsonPropertyName("content")]
        public string Content { get; set; }

        [JsonPropertyName("encoding")]
        public string Encoding { get; set; }

        [JsonPropertyName("download_url")]
        public string DownloadUrl { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }
    }

    internal sealed class GitHubContentUpdateResult
    {
        [JsonPropertyName("content")]
        public GitHubContentFile Content { get; set; }

        [JsonPropertyName("commit")]
        public GitHubCommitResult Commit { get; set; }
    }

    internal sealed class GitHubCommitResult
    {
        [JsonPropertyName("sha")]
        public string Sha { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }
    }

    internal sealed class GitHubWorkflowRunsResponse
    {
        [JsonPropertyName("total_count")]
        public int TotalCount { get; set; }

        [JsonPropertyName("workflow_runs")]
        public List<GitHubWorkflowRun> WorkflowRuns { get; set; } = new List<GitHubWorkflowRun>();
    }

    internal sealed class GitHubWorkflowRun
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("run_number")]
        public int RunNumber { get; set; }

        [JsonPropertyName("name")]
        public string Name { get; set; }

        [JsonPropertyName("display_title")]
        public string DisplayTitle { get; set; }

        [JsonPropertyName("event")]
        public string Event { get; set; }

        [JsonPropertyName("head_branch")]
        public string HeadBranch { get; set; }

        [JsonPropertyName("head_sha")]
        public string HeadSha { get; set; }

        [JsonPropertyName("status")]
        public string Status { get; set; }

        [JsonPropertyName("conclusion")]
        public string Conclusion { get; set; }

        [JsonPropertyName("created_at")]
        public DateTimeOffset? CreatedAt { get; set; }

        [JsonPropertyName("updated_at")]
        public DateTimeOffset? UpdatedAt { get; set; }

        [JsonPropertyName("html_url")]
        public string HtmlUrl { get; set; }
    }

    internal sealed class GitHubDeviceCode
    {
        [JsonPropertyName("device_code")]
        public string DeviceCode { get; set; }

        [JsonPropertyName("user_code")]
        public string UserCode { get; set; }

        [JsonPropertyName("verification_uri")]
        public string VerificationUri { get; set; }

        [JsonPropertyName("verification_uri_complete")]
        public string VerificationUriComplete { get; set; }

        [JsonPropertyName("expires_in")]
        public int ExpiresIn { get; set; }

        [JsonPropertyName("interval")]
        public int Interval { get; set; }
    }

    internal sealed class GitHubAccessTokenResponse
    {
        [JsonPropertyName("access_token")]
        public string AccessToken { get; set; }

        [JsonPropertyName("token_type")]
        public string TokenType { get; set; }

        [JsonPropertyName("scope")]
        public string Scope { get; set; }

        [JsonPropertyName("error")]
        public string Error { get; set; }

        [JsonPropertyName("error_description")]
        public string ErrorDescription { get; set; }

        [JsonPropertyName("error_uri")]
        public string ErrorUri { get; set; }

        [JsonPropertyName("interval")]
        public int? Interval { get; set; }
    }
}
