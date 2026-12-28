using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;

namespace Ink_Canvas.Helpers
{
    internal static class AppVersionFormatter
    {
        internal const int CommitDisplayLength = 7;

        internal static string FormatAssembly(Assembly assembly)
        {
            if (assembly == null) return "UNKNOWN";
            string informationalVersion = assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                .InformationalVersion;
            return FormatInformationalVersion(informationalVersion, assembly.GetName().Version);
        }

        internal static string FormatInformationalVersion(
            string informationalVersion,
            Version fallbackVersion = null)
        {
            ParseInformationalVersion(informationalVersion, fallbackVersion, out string releaseTag, out string commit);
            return string.IsNullOrWhiteSpace(commit)
                ? releaseTag
                : releaseTag + " (" + commit + ")";
        }

        internal static string GetReleaseTag(string informationalVersion, Version fallbackVersion = null)
        {
            ParseInformationalVersion(informationalVersion, fallbackVersion, out string releaseTag, out _);
            return releaseTag;
        }

        internal static string GetCommit(string informationalVersion)
        {
            ParseInformationalVersion(informationalVersion, null, out _, out string commit);
            return commit;
        }

        internal static bool TryReadFileMetadata(
            string path,
            out string releaseTag,
            out string displayVersion,
            out string commit)
        {
            releaseTag = null;
            displayVersion = null;
            commit = null;
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !System.IO.File.Exists(path))
                    return false;

                FileVersionInfo info = ReadFileVersionInfo(path);
                string productVersion = (info.ProductVersion ?? string.Empty).Trim();
                Version fallback = null;
                if (Version.TryParse(info.FileVersion, out Version parsedFallback))
                    fallback = parsedFallback;
                if (string.IsNullOrWhiteSpace(productVersion))
                    return false;

                releaseTag = GetReleaseTag(productVersion, fallback);
                displayVersion = FormatInformationalVersion(productVersion, fallback);
                commit = GetCommit(productVersion);
                return !string.IsNullOrWhiteSpace(releaseTag);
            }
            catch
            {
                return false;
            }
        }

        private static FileVersionInfo ReadFileVersionInfo(string path)
        {
            FileVersionInfo info = FileVersionInfo.GetVersionInfo(path);
            if (!string.IsNullOrWhiteSpace(info.ProductVersion) ||
                !Path.IsPathFullyQualified(path) ||
                path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                return info;
            }

            try
            {
                FileVersionInfo extended = FileVersionInfo.GetVersionInfo(@"\\?\" + path);
                if (!string.IsNullOrWhiteSpace(extended.ProductVersion))
                    return extended;
            }
            catch
            {
            }
            return info;
        }

        private static void ParseInformationalVersion(
            string informationalVersion,
            Version fallbackVersion,
            out string releaseTag,
            out string commit)
        {
            string raw = (informationalVersion ?? string.Empty).Trim();
            releaseTag = null;
            commit = null;
            if (raw.Length == 0)
            {
                releaseTag = FormatFallbackVersion(fallbackVersion);
                return;
            }

            int plusIndex = raw.IndexOf('+');
            if (plusIndex >= 0)
            {
                releaseTag = raw.Substring(0, plusIndex).Trim();
                commit = NormalizeCommit(raw.Substring(plusIndex + 1));
            }
            else if (TrySplitLegacyVersionAndCommit(raw, fallbackVersion, out string legacyTag, out string legacyCommit))
            {
                releaseTag = legacyTag;
                commit = legacyCommit;
            }
            else
            {
                releaseTag = raw;
            }

            if (string.IsNullOrWhiteSpace(releaseTag))
                releaseTag = FormatFallbackVersion(fallbackVersion);
        }

        private static bool TrySplitLegacyVersionAndCommit(
            string raw,
            Version fallbackVersion,
            out string releaseTag,
            out string commit)
        {
            releaseTag = null;
            commit = null;
            int dotIndex = raw.LastIndexOf('.');
            if (dotIndex <= 0 || dotIndex + 1 >= raw.Length)
                return false;

            string suffix = raw.Substring(dotIndex + 1).Trim();
            if (suffix.Length < CommitDisplayLength || !IsHexCommit(suffix))
                return false;

            string prefix = raw.Substring(0, dotIndex).Trim();
            if (prefix.Length == 0)
                return false;

            // .NET 6 builds used "<version>.<sha7>" instead of "<version>+<sha7>".
            // Only split it when the prefix belongs to the same assembly version, so
            // unusual uninterrupted preview tags keep their full text.
            string fallback = FormatFallbackVersion(fallbackVersion);
            bool matchesFallback = fallbackVersion != null &&
                (string.Equals(prefix, fallback, StringComparison.OrdinalIgnoreCase) ||
                 prefix.StartsWith(fallback + "-", StringComparison.OrdinalIgnoreCase));
            bool looksLikeFourPartVersion = HasFourNumericVersionParts(prefix);
            if (!matchesFallback && !looksLikeFourPartVersion)
                return false;

            releaseTag = prefix;
            commit = NormalizeCommit(suffix);
            return true;
        }

        private static bool IsHexCommit(string value)
        {
            foreach (char c in value)
            {
                bool hex = (c >= '0' && c <= '9') ||
                           (c >= 'a' && c <= 'f') ||
                           (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        private static bool HasFourNumericVersionParts(string prefix)
        {
            int dashIndex = prefix.IndexOf('-');
            string numericPart = dashIndex >= 0 ? prefix.Substring(0, dashIndex) : prefix;
            string[] parts = numericPart.Split('.');
            if (parts.Length != 4) return false;
            foreach (string part in parts)
            {
                if (part.Length == 0 || !int.TryParse(part, out _))
                    return false;
            }
            return true;
        }

        private static string NormalizeCommit(string metadata)
        {
            string normalized = (metadata ?? string.Empty).Trim();
            if (normalized.Length == 0) return null;
            int separatorIndex = normalized.IndexOfAny(new[] { '.', ' ', '\t', '\r', '\n' });
            if (separatorIndex > 0)
                normalized = normalized.Substring(0, separatorIndex);
            if (normalized.Length > CommitDisplayLength)
                normalized = normalized.Substring(0, CommitDisplayLength);
            return normalized;
        }

        private static string FormatFallbackVersion(Version version)
        {
            if (version == null) return "UNKNOWN";
            return version.Revision >= 0
                ? $"{version.Major}.{version.Minor}.{version.Build}.{version.Revision}"
                : version.ToString();
        }
    }
}
