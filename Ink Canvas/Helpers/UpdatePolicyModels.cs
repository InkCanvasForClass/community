using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ink_Canvas.Helpers
{
    internal enum UpdatePolicySeverity
    {
        Optional = 0,
        Recommended = 1,
        Required = 2,
        Critical = 3
    }

    internal enum UpdatePolicyDecisionStatus
    {
        UpToDate,
        UpdateAvailable,
        NotInRollout,
        NoMatchingStep,
        RevokedWithoutRoute,
        UpdaterTooOld,
        Expired,
        InvalidPolicy
    }

    internal sealed class UpdatePolicyDocument
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonProperty("channel")]
        public string Channel { get; set; }

        [JsonProperty("track")]
        public string Track { get; set; }

        [JsonProperty("revision")]
        public long Revision { get; set; }

        [JsonProperty("issuedAt")]
        public DateTimeOffset IssuedAt { get; set; }

        [JsonProperty("expiresAt")]
        public DateTimeOffset ExpiresAt { get; set; }

        [JsonProperty("latest")]
        public string Latest { get; set; }

        [JsonProperty("rolloutPercent")]
        public int? RolloutPercent { get; set; }

        [JsonProperty("minimumUpdaterVersion")]
        public string MinimumUpdaterVersion { get; set; }

        [JsonProperty("steps")]
        public List<UpdatePolicyStep> Steps { get; set; } = new List<UpdatePolicyStep>();

        [JsonProperty("revokedVersions")]
        public List<string> RevokedVersions { get; set; } = new List<string>();

        [JsonProperty("packages")]
        public Dictionary<string, UpdatePolicyPackage> Packages { get; set; } =
            new Dictionary<string, UpdatePolicyPackage>(StringComparer.OrdinalIgnoreCase);

        [JsonProperty("deviceOverrides")]
        public Dictionary<string, UpdatePolicyDeviceOverride> DeviceOverrides { get; set; } =
            new Dictionary<string, UpdatePolicyDeviceOverride>(StringComparer.OrdinalIgnoreCase);
    }

    internal sealed class UpdatePolicyStep
    {
        [JsonProperty("id")]
        public string Id { get; set; }

        [JsonProperty("from")]
        public UpdatePolicyVersionRange From { get; set; }

        [JsonProperty("target")]
        public string Target { get; set; }

        [JsonProperty("severity")]
        public string Severity { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }

        [JsonProperty("targetRuntime")]
        public string TargetRuntime { get; set; }

        [JsonProperty("deadline")]
        public DateTimeOffset? Deadline { get; set; }
    }

    internal sealed class UpdatePolicyVersionRange
    {
        [JsonProperty("minInclusive")]
        public string MinInclusive { get; set; }

        [JsonProperty("maxExclusive")]
        public string MaxExclusive { get; set; }
    }

    internal sealed class UpdatePolicyPackage
    {
        [JsonProperty("releaseTag")]
        public string ReleaseTag { get; set; }

        [JsonProperty("manifest")]
        public string Manifest { get; set; }

        [JsonProperty("manifestSha256")]
        public string ManifestSha256 { get; set; }
    }

    internal sealed class UpdatePolicyDeviceOverride
    {
        [JsonProperty("target")]
        public string Target { get; set; }

        [JsonProperty("severity")]
        public string Severity { get; set; }

        [JsonProperty("reason")]
        public string Reason { get; set; }

        [JsonProperty("targetRuntime")]
        public string TargetRuntime { get; set; }

        [JsonProperty("deadline")]
        public DateTimeOffset? Deadline { get; set; }

        [JsonProperty("allowDowngrade")]
        public bool AllowDowngrade { get; set; }
    }

    internal sealed class UpdatePolicyDecision
    {
        public UpdatePolicyDecisionStatus Status { get; set; }
        public bool HasUpdate => Status == UpdatePolicyDecisionStatus.UpdateAvailable;
        public bool IsMandatory => HasUpdate && UpdatePolicyEngine.OverridesAutoUpdateOff(Severity);
        public bool IsBlocking => HasUpdate && UpdatePolicyEngine.BlocksUsage(Severity);
        public UpdatePolicySeverity Severity { get; set; }
        public string Version { get; set; }
        public string Reason { get; set; }
        public string TargetRuntime { get; set; }
        public DateTimeOffset? Deadline { get; set; }
        public UpdatePolicyPackage Package { get; set; }
        public long PolicyRevision { get; set; }
        public string Error { get; set; }
    }

    internal static class UpdatePolicyEngine
    {
        internal const int SupportedSchemaVersion = 1;
        internal const int MaximumPolicyBytes = 256 * 1024;
        private static readonly Regex Sha256Pattern =
            new Regex("^[0-9a-fA-F]{64}$", RegexOptions.Compiled);

        internal static bool TryParseAndValidate(
            string json,
            string expectedChannel,
            string expectedTrack,
            out UpdatePolicyDocument policy,
            out string error)
        {
            policy = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Update policy is empty.";
                return false;
            }
            if (Encoding.UTF8.GetByteCount(json) > MaximumPolicyBytes)
            {
                error = "Update policy exceeds the maximum allowed size.";
                return false;
            }

            try
            {
                policy = JsonConvert.DeserializeObject<UpdatePolicyDocument>(json);
            }
            catch (Exception ex)
            {
                error = "Update policy JSON is invalid: " + ex.Message;
                return false;
            }

            return ValidateDocument(policy, expectedChannel, expectedTrack, out error);
        }

        internal static bool ValidateDocument(
            UpdatePolicyDocument policy,
            string expectedChannel,
            string expectedTrack,
            out string error)
        {
            if (policy == null)
            {
                error = "Update policy is null.";
                return false;
            }
            if (policy.SchemaVersion != SupportedSchemaVersion)
            {
                error = "Unsupported update policy schema version.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(expectedChannel) ||
                !string.Equals(policy.Channel, expectedChannel, StringComparison.OrdinalIgnoreCase))
            {
                error = "Update policy channel does not match the requested channel.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(expectedTrack) ||
                !string.Equals(policy.Track, expectedTrack, StringComparison.OrdinalIgnoreCase))
            {
                error = "Update policy track does not match the requested runtime track.";
                return false;
            }
            if (policy.Revision <= 0)
            {
                error = "Update policy revision must be positive.";
                return false;
            }
            if (policy.IssuedAt == default || policy.ExpiresAt == default ||
                policy.ExpiresAt <= policy.IssuedAt)
            {
                error = "Update policy validity window is invalid.";
                return false;
            }
            if (!IsReleaseVersion(policy.Latest))
            {
                error = "Update policy latest version is invalid.";
                return false;
            }
            if (policy.RolloutPercent.HasValue &&
                (policy.RolloutPercent.Value < 0 || policy.RolloutPercent.Value > 100))
            {
                error = "Update policy rolloutPercent must be between 0 and 100.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(policy.MinimumUpdaterVersion) &&
                !IsReleaseVersion(policy.MinimumUpdaterVersion))
            {
                error = "Update policy minimumUpdaterVersion is invalid.";
                return false;
            }
            if (policy.Steps == null)
            {
                error = "Update policy steps must be an array.";
                return false;
            }
            if (policy.RevokedVersions == null)
            {
                error = "Update policy revokedVersions must be an array.";
                return false;
            }
            if (policy.RevokedVersions.Any(v => !IsReleaseVersion(v)))
            {
                error = "Update policy contains an invalid revoked version.";
                return false;
            }
            if (policy.Packages == null)
            {
                error = "Update policy packages must be an object.";
                return false;
            }
            if (policy.DeviceOverrides == null)
            {
                error = "Update policy deviceOverrides must be an object.";
                return false;
            }

            foreach (KeyValuePair<string, UpdatePolicyPackage> entry in policy.Packages)
            {
                if (!IsReleaseVersion(entry.Key))
                {
                    error = "Update policy contains an invalid package version key.";
                    return false;
                }
                if (entry.Value == null ||
                    string.IsNullOrWhiteSpace(entry.Value.ReleaseTag) ||
                    entry.Value.ReleaseTag.IndexOfAny(new[] { '/', '\\', ':', ' ', '\t', '\r', '\n' }) >= 0 ||
                    !(string.Equals(entry.Value.ReleaseTag, entry.Key, StringComparison.OrdinalIgnoreCase) ||
                      entry.Value.ReleaseTag.StartsWith(entry.Key + "-", StringComparison.OrdinalIgnoreCase)) ||
                    string.IsNullOrWhiteSpace(entry.Value.Manifest) ||
                    !entry.Value.Manifest.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                    entry.Value.Manifest.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
                    !IsSha256(entry.Value.ManifestSha256))
                {
                    error = "Update policy package entry is invalid for version " + entry.Key + ".";
                    return false;
                }
            }

            foreach (KeyValuePair<string, UpdatePolicyDeviceOverride> entry in policy.DeviceOverrides)
            {
                if (!IsSha256(entry.Key))
                {
                    error = "Update policy contains an invalid device override hash.";
                    return false;
                }
                UpdatePolicyDeviceOverride deviceOverride = entry.Value;
                if (deviceOverride == null || !IsReleaseVersion(deviceOverride.Target))
                {
                    error = "Update policy device override has an invalid target.";
                    return false;
                }
                if (!policy.Packages.ContainsKey(deviceOverride.Target))
                {
                    error = "Update policy device override target has no package metadata.";
                    return false;
                }
                if (!TryParseSeverity(deviceOverride.Severity, out _))
                {
                    error = "Update policy device override has an invalid severity.";
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(deviceOverride.TargetRuntime) &&
                    !string.Equals(deviceOverride.TargetRuntime, "net6", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(deviceOverride.TargetRuntime, "net10", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Update policy device override has an invalid targetRuntime.";
                    return false;
                }
            }

            var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < policy.Steps.Count; i++)
            {
                error = null;
                UpdatePolicyStep step = policy.Steps[i];
                if (step == null || string.IsNullOrWhiteSpace(step.Id) || !ids.Add(step.Id))
                {
                    error = "Update policy step id is missing or duplicated.";
                    return false;
                }
                if (step.From == null || !ValidateRange(step.From, out error))
                {
                    if (string.IsNullOrWhiteSpace(error))
                    {
                        error = "Update policy step range is missing for " + step.Id + ".";
                    }
                    return false;
                }
                if (!IsReleaseVersion(step.Target) ||
                    AutoUpdateHelper.CompareReleaseVersions(step.Target, policy.Latest) > 0)
                {
                    error = "Update policy step target is invalid for " + step.Id + ".";
                    return false;
                }
                if (!TryParseSeverity(step.Severity, out _))
                {
                    error = "Update policy step severity is invalid for " + step.Id + ".";
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(step.TargetRuntime) &&
                    !string.Equals(step.TargetRuntime, "net6", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(step.TargetRuntime, "net10", StringComparison.OrdinalIgnoreCase))
                {
                    error = "Update policy step targetRuntime is invalid for " + step.Id + ".";
                    return false;
                }
                if (!policy.Packages.ContainsKey(step.Target))
                {
                    error = "Update policy package metadata is missing for " + step.Target + ".";
                    return false;
                }
                for (int j = 0; j < i; j++)
                {
                    if (RangesOverlap(policy.Steps[j].From, step.From))
                    {
                        error = "Update policy step ranges overlap: " +
                                policy.Steps[j].Id + " and " + step.Id + ".";
                        return false;
                    }
                }
            }

            error = null;
            return true;
        }

        internal static UpdatePolicyDecision Evaluate(
            UpdatePolicyDocument policy,
            string currentVersion,
            UpdateChannel channel,
            string track,
            string deviceId,
            DateTimeOffset utcNow,
            string expectedChannel = null)
        {
            string channelToken = expectedChannel ?? GetChannelToken(channel);
            if (!ValidateDocument(policy, channelToken, track, out string validationError))
                return Invalid(validationError);
            if (!IsReleaseVersion(currentVersion))
                return Invalid("Current version is invalid.");

            DateTimeOffset now = utcNow.ToUniversalTime();
            DateTimeOffset issuedAt = policy.IssuedAt.ToUniversalTime();
            DateTimeOffset expiresAt = policy.ExpiresAt.ToUniversalTime();
            if (now < issuedAt.Subtract(TimeSpan.FromMinutes(5)))
                return Invalid("Update policy is not valid yet.");
            if (now > expiresAt)
                return Status(UpdatePolicyDecisionStatus.Expired, "Update policy has expired.", policy);

            if (!string.IsNullOrWhiteSpace(policy.MinimumUpdaterVersion) &&
                AutoUpdateHelper.CompareReleaseVersions(currentVersion, policy.MinimumUpdaterVersion) < 0)
            {
                return Status(
                    UpdatePolicyDecisionStatus.UpdaterTooOld,
                    "This update route requires updater version " + policy.MinimumUpdaterVersion + ".",
                    policy);
            }

            if (!string.IsNullOrWhiteSpace(deviceId))
            {
                string deviceHash = HashDeviceId(deviceId);
                KeyValuePair<string, UpdatePolicyDeviceOverride> match = policy.DeviceOverrides
                    .FirstOrDefault(entry => string.Equals(
                        entry.Key,
                        deviceHash,
                        StringComparison.OrdinalIgnoreCase));
                if (match.Value != null)
                {
                    UpdatePolicyDeviceOverride deviceOverride = match.Value;
                    if (!string.IsNullOrWhiteSpace(deviceOverride.TargetRuntime) &&
                        !string.Equals(deviceOverride.TargetRuntime, track, StringComparison.OrdinalIgnoreCase))
                    {
                        return Invalid("Device override target runtime does not match the selected track.");
                    }
                    int comparison = AutoUpdateHelper.CompareReleaseVersions(
                        deviceOverride.Target,
                        currentVersion);
                    if (comparison < 0 && !deviceOverride.AllowDowngrade)
                        return Invalid("Device override would downgrade the current version.");
                    if (comparison == 0)
                    {
                        return Status(
                            UpdatePolicyDecisionStatus.UpToDate,
                            "Device override target is already installed.",
                            policy);
                    }
                    if (policy.RevokedVersions.Any(v =>
                        string.Equals(v, deviceOverride.Target, StringComparison.OrdinalIgnoreCase)))
                    {
                        return Invalid("Device override routes to a revoked target version.");
                    }
                    TryParseSeverity(deviceOverride.Severity, out UpdatePolicySeverity overrideSeverity);
                    overrideSeverity = ResolveEffectiveSeverity(
                        overrideSeverity,
                        deviceOverride.Deadline,
                        now);
                    policy.Packages.TryGetValue(deviceOverride.Target, out UpdatePolicyPackage overridePackage);
                    return new UpdatePolicyDecision
                    {
                        Status = UpdatePolicyDecisionStatus.UpdateAvailable,
                        Severity = overrideSeverity,
                        Version = NormalizeVersion(deviceOverride.Target),
                        Reason = string.IsNullOrWhiteSpace(deviceOverride.Reason)
                            ? "Device-specific update override"
                            : deviceOverride.Reason,
                        TargetRuntime = deviceOverride.TargetRuntime,
                        Deadline = deviceOverride.Deadline,
                        Package = overridePackage,
                        PolicyRevision = policy.Revision
                    };
                }
            }

            List<UpdatePolicyStep> matches = policy.Steps
                .Where(step => RangeContains(step.From, currentVersion))
                .ToList();
            if (matches.Count > 1)
                return Invalid("Multiple update policy steps match the current version.");
            if (matches.Count == 0)
            {
                if (policy.RevokedVersions.Any(v =>
                    string.Equals(v, currentVersion, StringComparison.OrdinalIgnoreCase)))
                {
                    return Status(
                        UpdatePolicyDecisionStatus.RevokedWithoutRoute,
                        "Current version is revoked and has no allowed next step.",
                        policy);
                }
                return AutoUpdateHelper.CompareReleaseVersions(currentVersion, policy.Latest) >= 0
                    ? Status(UpdatePolicyDecisionStatus.UpToDate, "Current version is up to date.", policy)
                    : Status(
                        UpdatePolicyDecisionStatus.NoMatchingStep,
                        "A newer version exists, but no policy step matches the current version.",
                        policy);
            }

            UpdatePolicyStep selected = matches[0];
            TryParseSeverity(selected.Severity, out UpdatePolicySeverity severity);
            severity = ResolveEffectiveSeverity(severity, selected.Deadline, now);
            if (AutoUpdateHelper.CompareReleaseVersions(selected.Target, currentVersion) <= 0)
                return Invalid("Update policy target must be newer than the current version.");
            if (policy.RevokedVersions.Any(v =>
                string.Equals(v, selected.Target, StringComparison.OrdinalIgnoreCase)))
            {
                return Invalid("Update policy routes to a revoked target version.");
            }

            int rollout = policy.RolloutPercent ?? 100;
            if (severity <= UpdatePolicySeverity.Recommended &&
                rollout < 100 &&
                !IsRolloutSelected(policy.Revision, selected.Target, deviceId, rollout))
            {
                return Status(
                    UpdatePolicyDecisionStatus.NotInRollout,
                    "This device is not in the configured rollout cohort.",
                    policy);
            }

            policy.Packages.TryGetValue(selected.Target, out UpdatePolicyPackage package);
            return new UpdatePolicyDecision
            {
                Status = UpdatePolicyDecisionStatus.UpdateAvailable,
                Severity = severity,
                Version = NormalizeVersion(selected.Target),
                Reason = selected.Reason,
                TargetRuntime = selected.TargetRuntime,
                Deadline = selected.Deadline,
                Package = package,
                PolicyRevision = policy.Revision
            };
        }

        internal static bool OverridesAutoUpdateOff(UpdatePolicySeverity severity)
        {
            return severity >= UpdatePolicySeverity.Required;
        }

        internal static bool AllowsSkip(UpdatePolicySeverity severity)
        {
            return severity <= UpdatePolicySeverity.Recommended;
        }

        internal static bool BlocksUsage(UpdatePolicySeverity severity)
        {
            return severity == UpdatePolicySeverity.Critical;
        }

        internal static UpdatePolicySeverity ResolveEffectiveSeverity(
            UpdatePolicySeverity severity,
            DateTimeOffset? deadline,
            DateTimeOffset utcNow)
        {
            if (!deadline.HasValue)
                return severity;
            return utcNow.ToUniversalTime() >= deadline.Value.ToUniversalTime()
                ? UpdatePolicySeverity.Critical
                : severity;
        }

        internal static bool BlocksUsage(
            UpdatePolicySeverity severity,
            DateTimeOffset? deadline,
            DateTimeOffset utcNow)
        {
            return ResolveEffectiveSeverity(severity, deadline, utcNow) == UpdatePolicySeverity.Critical;
        }

        internal static string GetChannelToken(UpdateChannel channel)
        {
            if (channel == UpdateChannel.Preview) return "preview";
            if (channel == UpdateChannel.Beta) return "beta";
            return "stable";
        }

        internal static string HashDeviceId(string deviceId)
        {
            string material = "ICC-CE-device-override-v1|" +
                              (deviceId ?? string.Empty).Trim().ToLowerInvariant();
            using (SHA256 sha = SHA256.Create())
            {
                byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(material));
                var builder = new StringBuilder(hash.Length * 2);
                foreach (byte value in hash)
                    builder.Append(value.ToString("x2"));
                return builder.ToString();
            }
        }

        internal static bool IsWithinValidityWindow(
            UpdatePolicyDocument policy,
            DateTimeOffset utcNow,
            TimeSpan? futureSkew = null)
        {
            if (policy == null || policy.IssuedAt == default || policy.ExpiresAt == default)
                return false;
            DateTimeOffset now = utcNow.ToUniversalTime();
            DateTimeOffset issuedAt = policy.IssuedAt.ToUniversalTime();
            DateTimeOffset expiresAt = policy.ExpiresAt.ToUniversalTime();
            TimeSpan skew = futureSkew ?? TimeSpan.FromMinutes(5);
            return now >= issuedAt.Subtract(skew) && now <= expiresAt;
        }

        internal static bool TryParseSeverity(string value, out UpdatePolicySeverity severity)
        {
            if (Enum.TryParse(value, true, out severity) && Enum.IsDefined(typeof(UpdatePolicySeverity), severity))
                return true;
            severity = UpdatePolicySeverity.Optional;
            return false;
        }

        internal static bool IsRolloutSelected(long revision, string target, string deviceId, int percentage)
        {
            if (percentage >= 100) return true;
            if (percentage <= 0) return false;
            string material = revision.ToString() + "|" +
                              NormalizeVersion(target) + "|" +
                              (deviceId ?? string.Empty);
            byte[] hash;
            using (SHA256 sha = SHA256.Create())
                hash = sha.ComputeHash(Encoding.UTF8.GetBytes(material));
            uint value = ((uint)hash[0] << 24) |
                         ((uint)hash[1] << 16) |
                         ((uint)hash[2] << 8) |
                         hash[3];
            return value % 100 < (uint)percentage;
        }

        private static bool ValidateRange(UpdatePolicyVersionRange range, out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(range.MinInclusive) &&
                string.IsNullOrWhiteSpace(range.MaxExclusive))
            {
                error = "Update policy range must have at least one bound.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(range.MinInclusive) && !IsReleaseVersion(range.MinInclusive))
            {
                error = "Update policy range minimum is invalid.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(range.MaxExclusive) && !IsReleaseVersion(range.MaxExclusive))
            {
                error = "Update policy range maximum is invalid.";
                return false;
            }
            if (!string.IsNullOrWhiteSpace(range.MinInclusive) &&
                !string.IsNullOrWhiteSpace(range.MaxExclusive) &&
                AutoUpdateHelper.CompareReleaseVersions(range.MinInclusive, range.MaxExclusive) >= 0)
            {
                error = "Update policy range minimum must be lower than maximum.";
                return false;
            }
            return true;
        }

        private static bool RangeContains(UpdatePolicyVersionRange range, string version)
        {
            if (!string.IsNullOrWhiteSpace(range.MinInclusive) &&
                AutoUpdateHelper.CompareReleaseVersions(version, range.MinInclusive) < 0)
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(range.MaxExclusive) &&
                AutoUpdateHelper.CompareReleaseVersions(version, range.MaxExclusive) >= 0)
            {
                return false;
            }
            return true;
        }

        private static bool RangesOverlap(UpdatePolicyVersionRange left, UpdatePolicyVersionRange right)
        {
            if (!string.IsNullOrWhiteSpace(left.MaxExclusive) &&
                !string.IsNullOrWhiteSpace(right.MinInclusive) &&
                AutoUpdateHelper.CompareReleaseVersions(left.MaxExclusive, right.MinInclusive) <= 0)
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(right.MaxExclusive) &&
                !string.IsNullOrWhiteSpace(left.MinInclusive) &&
                AutoUpdateHelper.CompareReleaseVersions(right.MaxExclusive, left.MinInclusive) <= 0)
            {
                return false;
            }
            return true;
        }

        private static bool IsReleaseVersion(string value)
        {
            return AutoUpdateHelper.TryParseReleaseVersion(value, out _, out _, out _);
        }

        private static string NormalizeVersion(string value)
        {
            return (value ?? string.Empty).Trim().TrimStart('v', 'V');
        }

        private static bool IsSha256(string value)
        {
            return !string.IsNullOrWhiteSpace(value) && Sha256Pattern.IsMatch(value);
        }

        private static UpdatePolicyDecision Invalid(string error)
        {
            return new UpdatePolicyDecision
            {
                Status = UpdatePolicyDecisionStatus.InvalidPolicy,
                Error = error
            };
        }

        private static UpdatePolicyDecision Status(
            UpdatePolicyDecisionStatus status,
            string message,
            UpdatePolicyDocument policy)
        {
            return new UpdatePolicyDecision
            {
                Status = status,
                Error = status == UpdatePolicyDecisionStatus.UpToDate ? null : message,
                PolicyRevision = policy?.Revision ?? 0
            };
        }
    }
}
