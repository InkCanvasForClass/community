using System;
using System.Collections.Generic;
using System.Text;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Newtonsoft.Json.Linq;

namespace InkCanvas.Calibration.Tests
{
    internal static class UpdatePolicyTests
    {
        private static readonly DateTimeOffset Now =
            new DateTimeOffset(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
        private static readonly string Hash = new string('a', 64);

        public static void RunAll()
        {
            ValidPolicyRoutesOneStepAtATime();
            MissingRouteDoesNotJumpToLatest();
            MalformedOrUnsafePoliciesFailClosed();
            RolloutIsDeterministicAndBypassedByMandatorySeverity();
            SeverityBehaviorMatchesPolicy();
            PolicyClientPrefersNewestRevisionAndCNBFallback();
            PolicyEngineIsEnabledOnlyForApprovedBoundaryAndNewer();
            DeviceOverrideRoutesOnlyTheMatchingDevice();
            DeadlineEscalatesRouteToBlockingCritical();
        }

        private static void ValidPolicyRoutesOneStepAtATime()
        {
            string json = CreatePolicy().ToString(Newtonsoft.Json.Formatting.None);
            Check(UpdatePolicyEngine.TryParseAndValidate(
                json, "stable", "net10", out UpdatePolicyDocument policy, out string error), error);

            UpdatePolicyDecision first = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.1", UpdateChannel.Release, "net10", "device-a", Now);
            Check(first.Status == UpdatePolicyDecisionStatus.UpdateAvailable, "v1 must have an update");
            Equal("1.8.1.4", first.Version, "v1 must stop at the mandatory bridge");
            Check(first.Severity == UpdatePolicySeverity.Required, "v1 bridge must be required");
            Check(first.IsMandatory, "required update must override auto-update off");
            Check(!first.IsBlocking, "required update must not block usage");

            UpdatePolicyDecision middle = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.4", UpdateChannel.Release, "net10", "device-a", Now);
            Check(middle.Status == UpdatePolicyDecisionStatus.UpdateAvailable, "v4 must advance");
            Equal("1.8.1.5", middle.Version, "v4 must use the v4-to-v5 step");
            Check(middle.Severity == UpdatePolicySeverity.Optional, "v4-to-v5 should remain optional");
            Check(!middle.IsMandatory, "optional update must respect auto-update off");

            UpdatePolicyDecision current = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.5", UpdateChannel.Release, "net10", "device-a", Now);
            Check(current.Status == UpdatePolicyDecisionStatus.UpToDate, "v5 must be up to date");
        }

        private static void MissingRouteDoesNotJumpToLatest()
        {
            JObject json = CreatePolicy();
            json["steps"] = new JArray(json["steps"][1]);
            UpdatePolicyDocument policy = Parse(json, "stable", "net10");
            UpdatePolicyDecision decision = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.2", UpdateChannel.Release, "net10", "device-a", Now);
            Check(decision.Status == UpdatePolicyDecisionStatus.NoMatchingStep,
                "a missing intermediate route must fail closed");
            Check(decision.Version == null, "policy evaluation must not fall through to latest");
        }

        private static void MalformedOrUnsafePoliciesFailClosed()
        {
            Check(!UpdatePolicyEngine.TryParseAndValidate(
                "{", "stable", "net10", out _, out _), "truncated JSON should fail");

            JObject wrongChannel = CreatePolicy();
            wrongChannel["channel"] = "beta";
            Check(!UpdatePolicyEngine.TryParseAndValidate(
                wrongChannel.ToString(), "stable", "net10", out _, out string channelError),
                "channel mismatch should fail");
            Check(channelError.Contains("channel"), "channel mismatch error should be descriptive");

            JObject overlapping = CreatePolicy();
            ((JArray)overlapping["steps"]).Add(new JObject
            {
                ["id"] = "overlap",
                ["from"] = new JObject
                {
                    ["minInclusive"] = "1.8.1.3",
                    ["maxExclusive"] = "1.8.1.4"
                },
                ["target"] = "1.8.1.5",
                ["severity"] = "optional"
            });
            Check(!UpdatePolicyEngine.TryParseAndValidate(
                overlapping.ToString(), "stable", "net10", out _, out string overlapError),
                "overlapping steps should fail");
            Check(overlapError.Contains("overlap"), "overlap error should be descriptive");

            JObject legacyTag = CreatePolicy();
            legacyTag["packages"]["1.8.1.4"]["releaseTag"] = "9.9.9.9";
            Check(!UpdatePolicyEngine.TryParseAndValidate(
                legacyTag.ToString(), "stable", "net10", out _, out string tagError),
                "policy release tag must refer to the configured target version");
            Check(tagError.Contains("package"), "release tag error should be descriptive");

            UpdatePolicyDocument expired = Parse(CreatePolicy(), "stable", "net10");
            UpdatePolicyDecision expiredDecision = UpdatePolicyEngine.Evaluate(
                expired, "1.8.1.1", UpdateChannel.Release, "net10", "device-a",
                new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero));
            Check(expiredDecision.Status == UpdatePolicyDecisionStatus.Expired,
                "expired policy must fail closed");

            UpdatePolicyDocument oldUpdater = Parse(CreatePolicy(), "stable", "net10");
            UpdatePolicyDecision oldDecision = UpdatePolicyEngine.Evaluate(
                oldUpdater, "1.8.0.99", UpdateChannel.Release, "net10", "device-a", Now);
            Check(oldDecision.Status == UpdatePolicyDecisionStatus.UpdaterTooOld,
                "old updater must be rejected by minimumUpdaterVersion");
        }

        private static void RolloutIsDeterministicAndBypassedByMandatorySeverity()
        {
            JObject json = CreatePolicy();
            json["rolloutPercent"] = 0;
            ((JObject)json["steps"][1])["severity"] = "optional";
            UpdatePolicyDocument optional = Parse(json, "stable", "net10");
            UpdatePolicyDecision skipped = UpdatePolicyEngine.Evaluate(
                optional, "1.8.1.4", UpdateChannel.Release, "net10", "device-a", Now);
            Check(skipped.Status == UpdatePolicyDecisionStatus.NotInRollout,
                "optional update must respect zero rollout");

            UpdatePolicyDecision first = UpdatePolicyEngine.Evaluate(
                optional, "1.8.1.1", UpdateChannel.Release, "net10", "device-a", Now);
            Check(first.Status == UpdatePolicyDecisionStatus.UpdateAvailable,
                "required update must bypass rollout");

            ((JObject)json["steps"][1])["severity"] = "critical";
            UpdatePolicyDocument critical = Parse(json, "stable", "net10");
            UpdatePolicyDecision forced = UpdatePolicyEngine.Evaluate(
                critical, "1.8.1.4", UpdateChannel.Release, "net10", "device-a", Now);
            Check(forced.Status == UpdatePolicyDecisionStatus.UpdateAvailable && forced.IsBlocking,
                "critical update must bypass rollout and block old usage");

            bool firstBucket = UpdatePolicyEngine.IsRolloutSelected(42, "1.8.1.5", "device-x", 37);
            bool secondBucket = UpdatePolicyEngine.IsRolloutSelected(42, "1.8.1.5", "device-x", 37);
            Check(firstBucket == secondBucket, "rollout bucket must be deterministic");
        }

        private static void SeverityBehaviorMatchesPolicy()
        {
            Check(!UpdatePolicyEngine.OverridesAutoUpdateOff(UpdatePolicySeverity.Optional),
                "optional must respect auto-update off");
            Check(!UpdatePolicyEngine.OverridesAutoUpdateOff(UpdatePolicySeverity.Recommended),
                "recommended must respect auto-update off");
            Check(UpdatePolicyEngine.OverridesAutoUpdateOff(UpdatePolicySeverity.Required),
                "required must override auto-update off");
            Check(UpdatePolicyEngine.OverridesAutoUpdateOff(UpdatePolicySeverity.Critical),
                "critical must override auto-update off");
            Check(UpdatePolicyEngine.AllowsSkip(UpdatePolicySeverity.Recommended),
                "recommended may be skipped");
            Check(!UpdatePolicyEngine.AllowsSkip(UpdatePolicySeverity.Required),
                "required may not be skipped");
            Check(UpdatePolicyEngine.BlocksUsage(UpdatePolicySeverity.Critical),
                "critical must block old usage");
            Check(!UpdatePolicyEngine.BlocksUsage(UpdatePolicySeverity.Required),
                "required must not block usage");
        }

        private static void PolicyClientPrefersNewestRevisionAndCNBFallback()
        {
            UpdatePolicyDocument cache = Parse(CreatePolicy(), "stable", "net10");
            cache.Revision = 110;
            JObject newerJson = CreatePolicy();
            newerJson["revision"] = 120;
            UpdatePolicyDocument newer = Parse(newerJson, "stable", "net10");
            JObject olderJson = CreatePolicy();
            olderJson["revision"] = 100;
            UpdatePolicyDocument older = Parse(olderJson, "stable", "net10");

            UpdatePolicyCandidate remoteNewer = UpdatePolicyClient.SelectPreferredPolicy(
                new[]
                {
                    new UpdatePolicySourceResult { Source = "CNB", Policy = newer },
                    new UpdatePolicySourceResult { Source = "GitHub", Policy = older }
                },
                cache,
                Now);
            Check(remoteNewer != null && !remoteNewer.UsedCache &&
                  remoteNewer.Policy.Revision == 120,
                "newest valid remote revision must win");

            UpdatePolicyCandidate staleRemote = UpdatePolicyClient.SelectPreferredPolicy(
                new[] { new UpdatePolicySourceResult { Source = "CNB", Policy = older } },
                cache,
                Now);
            Check(staleRemote != null && staleRemote.UsedCache &&
                  staleRemote.Policy.Revision == 110,
                "stale CNB mirror must not downgrade cached policy");

            JObject expiredJson = CreatePolicy();
            expiredJson["revision"] = 200;
            expiredJson["issuedAt"] = "2025-01-01T00:00:00Z";
            expiredJson["expiresAt"] = "2025-02-01T00:00:00Z";
            UpdatePolicyDocument expired = Parse(expiredJson, "stable", "net10");
            UpdatePolicyCandidate expiredRemote = UpdatePolicyClient.SelectPreferredPolicy(
                new[] { new UpdatePolicySourceResult { Source = "CNB", Policy = expired } },
                cache,
                Now);
            Check(expiredRemote != null && expiredRemote.UsedCache &&
                  expiredRemote.Policy.Revision == 110,
                "expired high-revision mirror must not replace a valid cache");

            List<KeyValuePair<string, string>> urls =
                UpdatePolicyClient.BuildSourceUrls(UpdateChannel.Release, "net10");
            Check(urls.Exists(pair => pair.Key == "GitHub" &&
                                      pair.Value.Contains("/community-release/") &&
                                      pair.Value.EndsWith("/update-policy/stable/net10.json")),
                "GitHub policy source URL is missing");
            Check(urls.Exists(pair => pair.Key == "CNB" &&
                                      pair.Value.EndsWith("/community-release/-/git/raw/update-policy/stable/net10.json")),
                "CNB policy source must mirror community-release");

            Equal(
                "2cf24dba5fb0a30e26e83b2ac5b9e29e1b161e5c1fa7425e73043362938b9824",
                UpdatePolicyClient.ComputeSha256Hex(Encoding.UTF8.GetBytes("hello")),
                "manifest SHA-256 helper must produce lowercase hex");

            var policyGroups = AutoUpdateHelper.BuildPolicyControlledLineGroups("1.8.1.10");
            Equal(
                "https://github.com/InkCanvasForClass/community-release/releases/download/1.8.1.10/InkCanvasForClass.CE.1.8.1.10.zip",
                string.Format(policyGroups[0].DownloadUrlFormat, "1.8.1.10"),
                "policy download URL must use community-release and the target release tag");
        }

        private static void PolicyEngineIsEnabledOnlyForApprovedBoundaryAndNewer()
        {
            Check(!AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.7"),
                "1.8.1.7 must remain on the legacy updater");
            Check(!AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.8-preview1"),
                "a preview of the bridge must not activate the policy engine");
            Check(!AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.9-preview1"),
                "a prerelease before 1.8.1.10 must remain on the legacy updater");
            Check(AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.8"),
                "the stable net6 bridge must use policy-controlled updates");
            Check(AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.9"),
                "the stable net10 bridge must use policy-controlled updates");
            Check(AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.10-preview1"),
                "published 1.8.1.10 preview builds must continue using policy-controlled updates");
            Check(AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.10-beta2"),
                "1.8.1.10 beta builds must continue using policy-controlled updates");
            Check(AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.11-preview1"),
                "future prerelease bases must remain policy controlled");
            Check(AutoUpdateHelper.UsesPolicyControlledUpdates("1.8.1.99"),
                "future stable versions must remain policy controlled");
        }

        private static void DeviceOverrideRoutesOnlyTheMatchingDevice()
        {
            JObject json = CreatePolicy();
            string deviceHash = UpdatePolicyEngine.HashDeviceId("Device-A");
            json["deviceOverrides"] = new JObject
            {
                [deviceHash] = new JObject
                {
                    ["target"] = "1.8.1.5",
                    ["severity"] = "critical",
                    ["reason"] = "Assigned test target"
                }
            };
            UpdatePolicyDocument policy = Parse(json, "stable", "net10");

            UpdatePolicyDecision assigned = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.1", UpdateChannel.Release, "net10", "device-a", Now);
            Check(assigned.Status == UpdatePolicyDecisionStatus.UpdateAvailable &&
                  assigned.Version == "1.8.1.5" &&
                  assigned.Severity == UpdatePolicySeverity.Critical &&
                  assigned.IsBlocking,
                "assigned device must follow its explicit override");

            UpdatePolicyDecision other = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.1", UpdateChannel.Release, "net10", "device-b", Now);
            Check(other.Status == UpdatePolicyDecisionStatus.UpdateAvailable &&
                  other.Version == "1.8.1.4" &&
                  other.Severity == UpdatePolicySeverity.Required,
                "unassigned device must remain on the normal chain");

            JObject bad = CreatePolicy();
            bad["deviceOverrides"] = new JObject
            {
                [deviceHash] = new JObject
                {
                    ["target"] = "9.9.9.9",
                    ["severity"] = "required"
                }
            };
            Check(!UpdatePolicyEngine.TryParseAndValidate(
                bad.ToString(), "stable", "net10", out _, out _),
                "device override without package metadata must fail validation");
        }

        private static void DeadlineEscalatesRouteToBlockingCritical()
        {
            JObject json = CreatePolicy();
            ((JObject)json["steps"][1])["severity"] = "required";
            ((JObject)json["steps"][1])["deadline"] = "2026-12-28T09:00:00Z";
            UpdatePolicyDocument policy = Parse(json, "stable", "net10");

            UpdatePolicyDecision beforeDeadline = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.4", UpdateChannel.Release, "net10", "device-a",
                new DateTimeOffset(2026, 12, 28, 8, 59, 59, TimeSpan.Zero));
            Check(beforeDeadline.Status == UpdatePolicyDecisionStatus.UpdateAvailable,
                "route before deadline must remain available");
            Check(beforeDeadline.Severity == UpdatePolicySeverity.Required,
                "route before deadline must keep configured severity");
            Check(!beforeDeadline.IsBlocking, "route before deadline must not block");

            UpdatePolicyDecision afterDeadline = UpdatePolicyEngine.Evaluate(
                policy, "1.8.1.4", UpdateChannel.Release, "net10", "device-a",
                new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero));
            Check(afterDeadline.Status == UpdatePolicyDecisionStatus.UpdateAvailable,
                "route after deadline must remain available");
            Check(afterDeadline.Severity == UpdatePolicySeverity.Critical,
                "route after deadline must escalate to critical");
            Check(afterDeadline.IsBlocking, "route after deadline must block usage");

            Check(UpdatePolicyEngine.BlocksUsage(
                    UpdatePolicySeverity.Optional,
                    new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero)),
                "deadline helper must treat equality as expired");
        }

        private static UpdatePolicyDocument Parse(JObject json, string channel, string track)
        {
            Check(UpdatePolicyEngine.TryParseAndValidate(
                json.ToString(), channel, track, out UpdatePolicyDocument policy, out string error), error);
            return policy;
        }

        private static JObject CreatePolicy()
        {
            return JObject.Parse(@"{
              ""schemaVersion"": 1,
              ""channel"": ""stable"",
              ""track"": ""net10"",
              ""revision"": 2026122801,
              ""issuedAt"": ""2026-12-28T00:00:00Z"",
              ""expiresAt"": ""2027-01-28T00:00:00Z"",
              ""latest"": ""1.8.1.5"",
              ""rolloutPercent"": 100,
              ""minimumUpdaterVersion"": ""1.8.1.0"",
              ""steps"": [
                {
                  ""id"": ""bridge-to-4"",
                  ""from"": { ""minInclusive"": ""0.0.0.0"", ""maxExclusive"": ""1.8.1.4"" },
                  ""target"": ""1.8.1.4"",
                  ""severity"": ""required"",
                  ""reason"": ""migration bridge""
                },
                {
                  ""id"": ""v4-to-v5"",
                  ""from"": { ""minInclusive"": ""1.8.1.4"", ""maxExclusive"": ""1.8.1.5"" },
                  ""target"": ""1.8.1.5"",
                  ""severity"": ""optional""
                }
              ],
              ""revokedVersions"": [],
              ""packages"": {
                ""1.8.1.4"": { ""releaseTag"": ""1.8.1.4"", ""manifest"": ""InkCanvasForClass.CE.1.8.1.4.manifest.json"", ""manifestSha256"": """ + new string('a', 64) + @""" },
                ""1.8.1.5"": { ""releaseTag"": ""1.8.1.5"", ""manifest"": ""InkCanvasForClass.CE.1.8.1.5.manifest.json"", ""manifestSha256"": """ + new string('b', 64) + @""" }
              }
            }");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Equal<T>(T expected, T actual, string message)
        {
            if (!Equals(expected, actual))
                throw new InvalidOperationException(message + $" (expected {expected}, got {actual})");
        }
    }
}
