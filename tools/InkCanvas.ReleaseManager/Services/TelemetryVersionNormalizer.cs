using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Ink_Canvas.Helpers;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class TelemetryVersionMapping
    {
        public string OriginalVersion { get; set; } = string.Empty;
        public string DisplayVersion { get; set; } = string.Empty;
        public string SortVersion { get; set; } = string.Empty;
        public string Channel { get; set; } = "stable";
        public bool IsAmbiguous { get; set; }
        public bool WasNormalized { get; set; }
    }

    internal static class TelemetryVersionNormalizer
    {
        private static readonly Regex EmbeddedVersionPattern = new Regex(
            @"^[vV]?(?<version>\d+\.\d+\.\d+(?:\.\d+)?(?:-(?:beta|preview)[1-9]\d*)?)",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static TelemetryVersionMapping Normalize(
            string rawVersion,
            IEnumerable<string> releaseTags)
        {
            string original = (rawVersion ?? string.Empty).Trim().TrimStart('v', 'V');
            bool parsedOk = ReleaseVersionHelper.TryParseVersion(
                original,
                out ReleaseVersionInfo parsed);
            if (!parsedOk || !string.IsNullOrWhiteSpace(parsed?.Channel))
            {
                string channel = string.IsNullOrWhiteSpace(parsed?.Channel)
                    ? "stable"
                    : parsed.Channel;
                return CreateMapping(original, original, channel);
            }

            string[] candidates = (releaseTags ?? Enumerable.Empty<string>())
                .Where(tag => !string.IsNullOrWhiteSpace(tag) &&
                              !ReleaseVersionHelper.IsAliasTag(tag))
                .Select(ReleaseVersionHelper.DeriveVersionFromReleaseTag)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(candidate =>
                    ReleaseVersionHelper.TryParseVersion(candidate, out ReleaseVersionInfo candidateInfo) &&
                    candidateInfo.BaseVersion == parsed.BaseVersion)
                .ToArray();
            if (candidates.Length == 1)
            {
                string resolved = candidates[0];
                ReleaseVersionHelper.TryParseVersion(resolved, out ReleaseVersionInfo resolvedInfo);
                string channel = string.IsNullOrWhiteSpace(resolvedInfo?.Channel)
                    ? "stable"
                    : resolvedInfo.Channel;
                return CreateMapping(
                    original,
                    resolved,
                    channel,
                    wasNormalized: !string.Equals(original, resolved, StringComparison.OrdinalIgnoreCase));
            }
            if (candidates.Length > 1)
            {
                string[] channels = candidates
                    .Select(candidate =>
                    {
                        ReleaseVersionHelper.TryParseVersion(candidate, out ReleaseVersionInfo info);
                        return string.IsNullOrWhiteSpace(info?.Channel) ? "stable" : info.Channel;
                    })
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                return CreateMapping(
                    original,
                    original,
                    channels.Length == 1 ? channels[0] : "unknown",
                    isAmbiguous: true);
            }
            return CreateMapping(original, original, "stable");
        }

        internal static int CompareVersions(string left, string right)
        {
            string leftKey = ExtractSortVersion(left);
            string rightKey = ExtractSortVersion(right);
            return AutoUpdateHelper.CompareReleaseVersions(leftKey, rightKey);
        }

        private static TelemetryVersionMapping CreateMapping(
            string original,
            string display,
            string channel,
            bool wasNormalized = false,
            bool isAmbiguous = false)
        {
            return new TelemetryVersionMapping
            {
                OriginalVersion = original,
                DisplayVersion = display,
                SortVersion = display,
                Channel = channel ?? "stable",
                WasNormalized = wasNormalized,
                IsAmbiguous = isAmbiguous
            };
        }

        private static string ExtractSortVersion(string value)
        {
            string text = (value ?? string.Empty).Trim();
            Match match = EmbeddedVersionPattern.Match(text);
            if (match.Success)
                return match.Groups["version"].Value.TrimStart('v', 'V');
            return text;
        }
    }
}
