using System;
using System.Collections.Generic;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.Models
{
    internal sealed class ReleaseManagerSettings
    {
        public string OAuthClientId { get; set; } = string.Empty;
        public bool RememberToken { get; set; } = true;
        public string SourceRepository { get; set; } = "InkCanvasForClass/community";
        public string ReleaseRepository { get; set; } = "InkCanvasForClass/community-release";
        public string PolicyBranch { get; set; } = "update-policy";
        public string WorkflowFile { get; set; } = "prerelease.yml";
        public string LastPolicyPath { get; set; } = "preview/net10.json";
        public string DeveloperPlatformBaseUrl { get; set; } = "https://dev-api.dy.ci/api";
        public string DeveloperPlatformSiteUrl { get; set; } = "https://developer.dy.ci";
        public string DeveloperSoftwareId { get; set; } = "7ee6a502";
        public string DeveloperServiceName { get; set; } = "ICC-CE";
        public string AnnouncementToken { get; set; } = "092fb28012b3985e2b84341c0643eab0";
    }

    internal sealed class PolicyFileDescriptor
    {
        public PolicyFileDescriptor(
            string path,
            string channel,
            string track,
            bool isSupported,
            string supportNoteKey)
        {
            Path = path;
            Channel = channel;
            Track = track;
            IsSupported = isSupported;
            SupportNoteKey = supportNoteKey;
        }

        public string Path { get; }
        public string Channel { get; }
        public string Track { get; }
        public bool IsSupported { get; }
        public string SupportNoteKey { get; }

        public static IReadOnlyList<PolicyFileDescriptor> KnownFiles { get; } =
            new[]
            {
                new PolicyFileDescriptor("stable/net6.json", "stable", "net6", true, "Policy_Active"),
                new PolicyFileDescriptor("stable/net10.json", "stable", "net10", true, "Policy_Active"),
                new PolicyFileDescriptor("beta/net10.json", "beta", "net10", true, "Policy_Active"),
                new PolicyFileDescriptor("preview/net10.json", "preview", "net10", true, "Policy_Active"),
                new PolicyFileDescriptor("beta/net6.json", "beta", "net6", false, "Policy_Net6PrereleaseUnsupported"),
                new PolicyFileDescriptor("preview/net6.json", "preview", "net6", false, "Policy_Net6PrereleaseUnsupported")
            };
    }

    internal sealed class PolicyFileSnapshot
    {
        public PolicyFileDescriptor Descriptor { get; set; }
        public string Sha { get; set; }
        public string Json { get; set; }
        public DateTimeOffset LoadedAt { get; set; }
    }

    internal enum ReleaseRoute
    {
        PreviewTag,
        BetaTag,
        StableNet10,
        StableNet6,
        JointStableDraft,
        JointStablePublishTag
    }

    internal sealed class ReleaseLaunchRequest
    {
        public ReleaseRoute Route { get; set; }
        public string Version { get; set; } = string.Empty;
        public string RefSha { get; set; } = string.Empty;
        public bool Draft { get; set; }
        public string Severity { get; set; } = "optional";
    }

    internal sealed class ReleaseLaunchContext
    {
        public GitHubBranch Net10Branch { get; set; }
        public GitHubBranch Net6Branch { get; set; }
        public List<GitHubTag> SourceTags { get; set; } = new List<GitHubTag>();
        public List<GitHubRelease> Releases { get; set; } = new List<GitHubRelease>();
        public string SuggestedPreviewVersion { get; set; }
        public string SuggestedBetaVersion { get; set; }
        public string SuggestedStableVersion { get; set; }
    }

    internal sealed class PackageImportSelection
    {
        public string Version { get; set; }
        public string ReleaseTag { get; set; }
        public string Manifest { get; set; }
        public string ManifestSha256 { get; set; }
    }

    internal sealed class ReleaseActionResult
    {
        public string Summary { get; set; }
        public string Url { get; set; }
    }

    internal sealed class ReleasePolicyReference
    {
        public string PolicyPath { get; set; }
        public string Channel { get; set; }
        public string Track { get; set; }
        public string PackageVersion { get; set; }
        public string ReleaseTag { get; set; }
        public string Manifest { get; set; }
        public string ManifestSha256 { get; set; }
    }
}
