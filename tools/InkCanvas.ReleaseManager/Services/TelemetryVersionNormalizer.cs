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
            if (!ReleaseVersionHelper.TryParseVersion(original, out ReleaseVersionInfo parsed) ||
                !string.IsNullOrWhiteSpace(parsed.Channel))
            {
                return CreateMapping(original, original, false);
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
                return CreateMapping(
                    original,
                    resolved,
                    wasNormalized: !string.Equals(original, resolved, StringComparison.OrdinalIgnoreCase));
            }
            if (candidates.Length > 1)
                return CreateMapping(original, original, isAmbiguous: true);
            return CreateMapping(original, original, false);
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
            bool wasNormalized = false,
            bool isAmbiguous = false)
        {
            return new TelemetryVersionMapping
            {
                OriginalVersion = original,
                DisplayVersion = display,
                SortVersion = display,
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
