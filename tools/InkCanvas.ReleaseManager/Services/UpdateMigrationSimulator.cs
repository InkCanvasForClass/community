using System;
using System.Collections.Generic;
using Ink_Canvas.Helpers;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class UpdateSimulationHop
    {
        public string FromVersion { get; set; } = string.Empty;
        public string ToVersion { get; set; } = string.Empty;
        public UpdatePolicySeverity Severity { get; set; }
        public string Reason { get; set; } = string.Empty;
        public bool IsLegacyBridge { get; set; }
        public UpdatePolicyPackage Package { get; set; }
    }

    internal sealed class UpdateSimulationPlan
    {
        public string StartVersion { get; set; } = string.Empty;
        public string EffectiveStartVersion { get; set; } = string.Empty;
        public string RuntimeTrack { get; set; } = string.Empty;
        public string BridgeVersion { get; set; } = string.Empty;
        public string FinalVersion { get; set; } = string.Empty;
        public bool RequiresLegacyBridge { get; set; }
        public bool TrackMismatch { get; set; }
        public List<UpdateSimulationHop> Hops { get; } = new List<UpdateSimulationHop>();
        public UpdatePolicyDecision FirstPolicyDecision { get; set; }
        public UpdatePolicyDecision TerminalDecision { get; set; }
    }

    internal static class UpdateMigrationSimulator
    {
        private const int MaximumPolicyHops = 32;

        private static readonly IReadOnlyDictionary<string, string> PublishedRuntimes =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["1.8.1.0"] = "net6",
                ["1.8.1.1"] = "net10",
                ["1.8.1.2"] = "net10",
                ["1.8.1.3"] = "net6",
                ["1.8.1.4"] = "net10",
                ["1.8.1.5"] = "net10",
                ["1.8.1.6"] = "net6",
                ["1.8.1.7"] = "net10",
                ["1.8.1.8"] = "net6",
                ["1.8.1.9"] = "net10"
            };

        internal static UpdateSimulationPlan Simulate(
            UpdatePolicyDocument policy,
            string currentVersion,
            UpdateChannel channel,
            string track,
            string deviceId,
            DateTimeOffset utcNow,
            string expectedChannel)
        {
            string start = NormalizeVersion(currentVersion);
            string normalizedTrack = (track ?? string.Empty).Trim().ToLowerInvariant();
            var plan = new UpdateSimulationPlan
            {
                StartVersion = start,
                EffectiveStartVersion = start,
                FinalVersion = start
            };

            string cursor = start;
            if (PublishedRuntimes.TryGetValue(start, out string runtime))
            {
                plan.RuntimeTrack = runtime;
                if (AutoUpdateHelper.CompareReleaseVersions(start, "1.8.1.8") < 0)
                {
                    string bridge = runtime == "net6" ? "1.8.1.8" : "1.8.1.9";
                    plan.RequiresLegacyBridge = true;
                    plan.BridgeVersion = bridge;
                    plan.EffectiveStartVersion = bridge;
                    plan.FinalVersion = bridge;
                    plan.Hops.Add(new UpdateSimulationHop
                    {
                        FromVersion = start,
                        ToVersion = bridge,
                        Severity = UpdatePolicySeverity.Required,
                        IsLegacyBridge = true
                    });
                    if (!string.Equals(runtime, normalizedTrack, StringComparison.OrdinalIgnoreCase))
                    {
                        plan.TrackMismatch = true;
                        return plan;
                    }
                    cursor = bridge;
                }
                else if (!string.Equals(
                             runtime,
                             normalizedTrack,
                             StringComparison.OrdinalIgnoreCase))
                {
                    plan.TrackMismatch = true;
                    return plan;
                }
            }

            for (int hopIndex = 0; hopIndex < MaximumPolicyHops; hopIndex++)
            {
                UpdatePolicyDecision decision = UpdatePolicyEngine.Evaluate(
                    policy,
                    cursor,
                    channel,
                    normalizedTrack,
                    deviceId,
                    utcNow,
                    expectedChannel);
                plan.TerminalDecision = decision;
                if (!decision.HasUpdate)
                {
                    plan.FinalVersion = cursor;
                    break;
                }

                plan.FirstPolicyDecision ??= decision;
                plan.Hops.Add(new UpdateSimulationHop
                {
                    FromVersion = cursor,
                    ToVersion = decision.Version,
                    Severity = decision.Severity,
                    Reason = decision.Reason ?? string.Empty,
                    Package = decision.Package
                });
                string next = NormalizeVersion(decision.Version);
                if (AutoUpdateHelper.CompareReleaseVersions(next, cursor) <= 0)
                {
                    plan.FinalVersion = cursor;
                    break;
                }
                cursor = next;
                plan.FinalVersion = cursor;
            }

            return plan;
        }

        private static string NormalizeVersion(string value)
        {
            string normalized = (value ?? string.Empty).Trim().TrimStart('v', 'V');
            return ReleaseVersionHelper.TryParseVersion(normalized, out ReleaseVersionInfo info)
                ? info.Normalized
                : normalized;
        }
    }
}
