using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Ink_Canvas.Helpers;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class ReleaseVersionInfo
    {
        public string Normalized { get; set; }
        public Version BaseVersion { get; set; }
        public string Channel { get; set; }
        public int Sequence { get; set; }
        public bool HasFourPartBase { get; set; }
    }

    internal static class ReleaseVersionHelper
    {
        private static readonly Regex VersionPattern = new Regex(
            @"^[vV]?(?<base>\d+\.\d+\.\d+(?:\.\d+)?)(?:-(?<channel>beta|preview)(?<sequence>[1-9]\d*))?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static bool TryParseVersion(string value, out ReleaseVersionInfo info)
        {
            info = null;
            Match match = VersionPattern.Match((value ?? string.Empty).Trim());
            if (!match.Success ||
                !Version.TryParse(match.Groups["base"].Value, out Version baseVersion))
            {
                return false;
            }

            string normalized = (value ?? string.Empty).Trim().TrimStart('v', 'V');
            string channel = match.Groups["channel"].Success
                ? match.Groups["channel"].Value.ToLowerInvariant()
                : string.Empty;
            int sequence = 0;
            if (!string.IsNullOrEmpty(channel) &&
                (!int.TryParse(match.Groups["sequence"].Value, out sequence) || sequence <= 0))
            {
                return false;
            }

            info = new ReleaseVersionInfo
            {
                Normalized = normalized,
                BaseVersion = baseVersion,
                Channel = channel,
                Sequence = sequence,
                HasFourPartBase = match.Groups["base"].Value.Split('.').Length == 4
            };
            return true;
        }

        internal static bool IsAliasTag(string tag)
        {
            return !string.IsNullOrWhiteSpace(tag) &&
                   (tag.EndsWith("-net6", StringComparison.OrdinalIgnoreCase) ||
                    tag.EndsWith("-net10", StringComparison.OrdinalIgnoreCase));
        }

        internal static string DeriveVersionFromReleaseTag(string tag)
        {
            string value = (tag ?? string.Empty).Trim();
            if (value.EndsWith("-net6", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - "-net6".Length);
            else if (value.EndsWith("-net10", StringComparison.OrdinalIgnoreCase))
                value = value.Substring(0, value.Length - "-net10".Length);

            return TryParseVersion(value, out ReleaseVersionInfo info)
                ? info.Normalized
                : value;
        }

        internal static bool ValidatePreviewTagVersion(string version, string expectedChannel, out string error)
        {
            error = null;
            if (!TryParseVersion(version, out ReleaseVersionInfo info) ||
                !info.HasFourPartBase ||
                !string.Equals(info.Channel, expectedChannel, StringComparison.OrdinalIgnoreCase) ||
                info.Sequence <= 0)
            {
                error = "Pre-release version must use four numeric parts and end with -" +
                        expectedChannel + "N (N >= 1).";
                return false;
            }
            if (info.Normalized.IndexOf("-net6", StringComparison.OrdinalIgnoreCase) >= 0 ||
                info.Normalized.IndexOf("-net10", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                error = "Version tag must not include a runtime alias suffix.";
                return false;
            }
            return true;
        }

        internal static bool ValidateStableVersion(string version, out string error)
        {
            error = null;
            if (!TryParseVersion(version, out ReleaseVersionInfo info) ||
                !info.HasFourPartBase ||
                !string.IsNullOrEmpty(info.Channel))
            {
                error = "Stable version must contain exactly four numeric parts.";
                return false;
            }
            return true;
        }

        internal static bool IsVersionAtLeastPolicyBoundary(string version)
        {
            if (!TryParseVersion(DeriveVersionFromReleaseTag(version), out ReleaseVersionInfo info))
                return false;
            return info.BaseVersion.CompareTo(new Version(1, 8, 1, 10)) >= 0;
        }

        internal static string SuggestPreReleaseVersion(
            IEnumerable<GitHubRelease> releases,
            IEnumerable<GitHubTag> tags,
            string channel)
        {
            List<ReleaseVersionInfo> versions = CollectVersions(releases, tags);
            Version highestBase = versions
                .Where(v => v.HasFourPartBase)
                .Select(v => v.BaseVersion)
                .DefaultIfEmpty(new Version(1, 8, 1, 10))
                .Max();

            int maxSequence = versions
                .Where(v => v.HasFourPartBase &&
                            v.BaseVersion == highestBase &&
                            !string.IsNullOrEmpty(v.Channel))
                .Select(v => v.Sequence)
                .DefaultIfEmpty(0)
                .Max();

            return highestBase.ToString(4) + "-" + channel.ToLowerInvariant() + (maxSequence + 1);
        }

        internal static string SuggestStableVersion(
            IEnumerable<GitHubRelease> releases,
            IEnumerable<GitHubTag> tags)
        {
            List<ReleaseVersionInfo> versions = CollectVersions(releases, tags);
            List<ReleaseVersionInfo> fourPart = versions.Where(v => v.HasFourPartBase).ToList();
            if (fourPart.Count == 0)
                return "1.8.1.10";

            Version highestBase = fourPart.Max(v => v.BaseVersion);
            bool stableExists = fourPart.Any(v =>
                v.BaseVersion == highestBase && string.IsNullOrEmpty(v.Channel));
            if (stableExists)
            {
                highestBase = new Version(
                    highestBase.Major,
                    highestBase.Minor,
                    highestBase.Build,
                    highestBase.Revision + 1);
            }
            return highestBase.ToString(4);
        }

        internal static int CompareReleaseTags(string left, string right)
        {
            return AutoUpdateHelper.CompareReleaseVersions(
                DeriveVersionFromReleaseTag(left),
                DeriveVersionFromReleaseTag(right));
        }

        private static List<ReleaseVersionInfo> CollectVersions(
            IEnumerable<GitHubRelease> releases,
            IEnumerable<GitHubTag> tags)
        {
            var candidates = new List<string>();
            if (releases != null)
            {
                candidates.AddRange(releases
                    .Where(r => r != null && !string.IsNullOrWhiteSpace(r.TagName))
                    .Select(r => DeriveVersionFromReleaseTag(r.TagName)));
            }
            if (tags != null)
            {
                candidates.AddRange(tags
                    .Where(t => t != null && !string.IsNullOrWhiteSpace(t.Name))
                    .Select(t => DeriveVersionFromReleaseTag(t.Name)));
            }

            return candidates
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(value =>
                {
                    TryParseVersion(value, out ReleaseVersionInfo info);
                    return info;
                })
                .Where(info => info != null)
                .ToList();
        }
    }
}
