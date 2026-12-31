using System;
using System.Text.RegularExpressions;

namespace Ink_Canvas.Helpers
{
    internal enum UpdateChannel
    {
        Release = 0,
        Preview = 1,
        Beta = 2
    }

    internal static class AutoUpdateHelper
    {
        private static readonly Regex ReleaseVersionPattern = new Regex(
            @"^[vV]?(?<base>\d+\.\d+\.\d+(?:\.\d+)?)(?:-(?<channel>beta|preview)(?<sequence>[1-9]\d*))?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);

        internal static bool TryParseReleaseVersion(
            string value,
            out Version baseVersion,
            out string preReleaseChannel,
            out int preReleaseSequence)
        {
            baseVersion = null;
            preReleaseChannel = null;
            preReleaseSequence = 0;
            Match match = ReleaseVersionPattern.Match((value ?? string.Empty).Trim());
            if (!match.Success || !Version.TryParse(match.Groups["base"].Value, out baseVersion))
                return false;
            if (match.Groups["channel"].Success)
            {
                preReleaseChannel = match.Groups["channel"].Value.ToLowerInvariant();
                if (!int.TryParse(match.Groups["sequence"].Value, out preReleaseSequence) ||
                    preReleaseSequence <= 0)
                {
                    return false;
                }
            }
            return true;
        }

        internal static int CompareReleaseVersions(string left, string right)
        {
            bool leftParsed = TryParseReleaseVersion(
                left,
                out Version leftBase,
                out string leftChannel,
                out int leftSequence);
            bool rightParsed = TryParseReleaseVersion(
                right,
                out Version rightBase,
                out string rightChannel,
                out int rightSequence);
            if (!leftParsed || !rightParsed)
            {
                return StringComparer.OrdinalIgnoreCase.Compare(
                    NormalizeVersion(left),
                    NormalizeVersion(right));
            }

            int baseComparison = leftBase.CompareTo(rightBase);
            if (baseComparison != 0)
                return baseComparison;

            bool leftStable = string.IsNullOrEmpty(leftChannel);
            bool rightStable = string.IsNullOrEmpty(rightChannel);
            if (leftStable != rightStable)
                return leftStable ? 1 : -1;
            if (leftStable)
                return 0;

            int sequenceComparison = leftSequence.CompareTo(rightSequence);
            if (sequenceComparison != 0)
                return sequenceComparison;
            return StringComparer.OrdinalIgnoreCase.Compare(leftChannel, rightChannel);
        }

        private static string NormalizeVersion(string value)
        {
            return (value ?? string.Empty).Trim().TrimStart('v', 'V');
        }
    }
}
