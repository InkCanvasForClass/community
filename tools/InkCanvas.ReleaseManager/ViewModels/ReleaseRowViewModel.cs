using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed class ReleaseAssetRowViewModel
    {
        private static readonly CultureInfo Culture = CultureInfo.InvariantCulture;

        internal ReleaseAssetRowViewModel(GitHubReleaseAsset asset)
        {
            Name = asset.Name ?? string.Empty;
            Size = asset.Size;
            DownloadCount = asset.DownloadCount;
            DownloadUrl = asset.BrowserDownloadUrl;
            Digest = asset.Digest;
        }

        public string Name { get; }
        public long Size { get; }
        public long DownloadCount { get; }
        public string DownloadUrl { get; }
        public string Digest { get; }

        public string SizeText
        {
            get
            {
                if (Size >= 1024L * 1024L * 1024L)
                    return (Size / (1024d * 1024d * 1024d)).ToString("F2", Culture) + " GB";
                if (Size >= 1024L * 1024L)
                    return (Size / (1024d * 1024d)).ToString("F1", Culture) + " MB";
                if (Size >= 1024L)
                    return (Size / 1024d).ToString("F1", Culture) + " KB";
                return Size.ToString(Culture) + " B";
            }
        }

        public string DownloadCountText =>
            Loc.Format("Asset_Downloads", DownloadCount.ToString("N0", Culture));
    }

    internal sealed class ReleaseRowViewModel : ObservableObject
    {
        private static readonly Regex ChannelMarker = new Regex(
            @"icc-update-channel:\s*(stable|beta|preview)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private string _policyReferencesText = string.Empty;
        private string _policyReferencesTone = "neutral";

        internal ReleaseRowViewModel(GitHubRelease release)
        {
            Id = release.Id;
            TagName = release.TagName ?? string.Empty;
            Title = string.IsNullOrWhiteSpace(release.Name) ? TagName : release.Name;
            Body = release.Body ?? string.Empty;
            Draft = release.Draft;
            Prerelease = release.Prerelease;
            CreatedAt = release.CreatedAt;
            PublishedAt = release.PublishedAt;
            HtmlUrl = release.HtmlUrl;
            TargetCommitish = release.TargetCommitish;
            Version = ReleaseVersionHelper.DeriveVersionFromReleaseTag(TagName);
            IsAlias = ReleaseVersionHelper.IsAliasTag(TagName) ||
                      Title.IndexOf("legacy alias", StringComparison.OrdinalIgnoreCase) >= 0;

            Match marker = ChannelMarker.Match(Body);
            if (marker.Success)
            {
                Channel = marker.Groups[1].Value.ToLowerInvariant();
            }
            else if (TagName.IndexOf("-preview", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Channel = "preview";
            }
            else if (TagName.IndexOf("-beta", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                Channel = "beta";
            }
            else
            {
                Channel = "stable";
            }

            Assets = (release.Assets ?? new List<GitHubReleaseAsset>())
                .Select(asset => new ReleaseAssetRowViewModel(asset))
                .ToList();
            TotalDownloads = Assets.Sum(asset => asset.DownloadCount);
            ManifestAsset = Assets.FirstOrDefault(asset =>
                asset.Name.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase));
            DisplayTime = PublishedAt ?? CreatedAt;
            DisplayTimeText = DisplayTime.HasValue
                ? DisplayTime.Value.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)
                : "—";
            MetaText = Loc.Format(
                "Release_Meta",
                DisplayTimeText,
                Assets.Count,
                TotalDownloads);
        }

        public long Id { get; }
        public string TagName { get; }
        public string Title { get; }
        public string Body { get; }
        public bool Draft { get; }
        public bool Prerelease { get; }
        public DateTimeOffset? CreatedAt { get; }
        public DateTimeOffset? PublishedAt { get; }
        public string HtmlUrl { get; }
        public string TargetCommitish { get; }
        public string Version { get; }
        public bool IsAlias { get; }
        public string Channel { get; }
        public IReadOnlyList<ReleaseAssetRowViewModel> Assets { get; }
        public ReleaseAssetRowViewModel ManifestAsset { get; }
        public long TotalDownloads { get; }
        public DateTimeOffset? DisplayTime { get; }
        public string DisplayTimeText { get; }
        public string MetaText { get; }
        public bool IsPublished => !Draft;
        public bool IsStable =>
            string.Equals(Channel, "stable", StringComparison.OrdinalIgnoreCase) &&
            !Prerelease &&
            !Draft &&
            !IsAlias;

        public string ChannelLabel => Channel switch
        {
            "preview" => Loc.Get("Channel_Preview"),
            "beta" => Loc.Get("Channel_Beta"),
            _ => Loc.Get("Channel_Stable")
        };

        public string ChannelTone => Channel;
        public string KindBadgeText => Draft
            ? Loc.Get("Badge_Draft")
            : IsAlias
                ? Loc.Get("Badge_LegacyAlias")
                : string.Empty;
        public bool HasKindBadge => !string.IsNullOrWhiteSpace(KindBadgeText);
        public string KindBadgeTone => Draft ? "draft" : "alias";

        public string PolicyReferencesText
        {
            get => _policyReferencesText;
            private set => SetProperty(ref _policyReferencesText, value ?? string.Empty);
        }

        public string PolicyReferencesTone
        {
            get => _policyReferencesTone;
            private set => SetProperty(ref _policyReferencesTone, value ?? "neutral");
        }

        internal void SetPolicyReferences(string text, string tone)
        {
            PolicyReferencesText = text;
            PolicyReferencesTone = tone;
        }
    }
}
