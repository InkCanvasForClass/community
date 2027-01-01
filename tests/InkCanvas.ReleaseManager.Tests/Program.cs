using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Documents;
using System.Xml.Linq;
using Ink_Canvas.Helpers;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;
using InkCanvas.ReleaseManager.ViewModels;

namespace InkCanvas.ReleaseManager.Tests
{
    internal static class Program
    {
        private static int _passed;
        private static int _failed;

        private static int Main()
        {
            Run("version ordering and tag normalization", TestVersionOrdering);
            Run("policy JSON round-trip and validation", TestPolicyRoundTrip);
            Run("demo policy snapshots are all valid", TestDemoPolicies);
            Run("policy editor simulation and error state", TestPolicyEditor);
            Run("release route validation and workflow plans", TestReleaseLaunchPlans);
            Run("release version suggestions", TestVersionSuggestions);
            Run("release notes renderer", TestReleaseNotesRenderer);
            Run("localization resource parity", TestResourceParity);
            Run("credential manager round-trip", TestCredentialStore);
            Run("loopback OAuth callback server", TestLoopbackCallbackServer);
            Run("built-in GitHub OAuth client id", TestBuiltInGitHubClientId);
            Run("developer platform client parsing and refresh", TestDeveloperPlatformClient);
            Run("telemetry trace pagination and device extraction", TestTelemetryTracePagination);
            Run("telemetry unique-device aggregation", TestTelemetryTraceAggregation);
            Run("telemetry detail preview and formatting", TestTelemetryDetailFormatting);
            Run("recent telemetry paging and filtering", TestRecentTelemetryPagingAndFilters);
            Run("telemetry full cache and incremental sync", TestTelemetryHistoryCache);
            Run("telemetry version normalization and sorting", TestTelemetryVersionNormalization);
            Run("demo developer platform data", TestDemoDeveloperData);
            Run("update migration simulation from 1.8.1.0+", TestUpdateMigrationSimulation);

            Console.WriteLine("RESULT=" + (_failed == 0 ? "PASS" : "FAIL") +
                              " passed=" + _passed + " failed=" + _failed);
            return _failed == 0 ? 0 : 1;
        }

        private static void TestVersionOrdering()
        {
            Check(ReleaseVersionHelper.TryParseVersion("v1.8.1.10-beta2", out ReleaseVersionInfo info),
                "version should parse with v prefix");
            Check(info.Channel == "beta" && info.Sequence == 2 && info.HasFourPartBase,
                "parsed version metadata should be preserved");

            Check(ReleaseVersionHelper.CompareReleaseTags("1.8.1.10", "1.8.1.10-preview1") > 0,
                "stable must sort after prerelease");
            Check(ReleaseVersionHelper.CompareReleaseTags("1.8.1.10-preview2", "1.8.1.10-preview1") > 0,
                "higher preview sequence must sort later");
            Check(ReleaseVersionHelper.DeriveVersionFromReleaseTag("1.8.1.12-net6") == "1.8.1.12",
                "legacy net6 alias tag must normalize to package version");
            Check(ReleaseVersionHelper.DeriveVersionFromReleaseTag("1.8.1.10-preview4-net10") ==
                  "1.8.1.10-preview4",
                "legacy net10 alias tag must normalize to package version");
            Check(ReleaseVersionHelper.IsAliasTag("1.8.1.12-net6") &&
                  !ReleaseVersionHelper.IsAliasTag("1.8.1.13-preview1"),
                "alias detection must distinguish runtime alias tags");
        }

        private static void TestPolicyRoundTrip()
        {
            DateTimeOffset issued = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
            var document = new UpdatePolicyDocument
            {
                SchemaVersion = 1,
                Channel = "stable",
                Track = "net10",
                Revision = 2026122802,
                IssuedAt = issued,
                ExpiresAt = issued.AddDays(180),
                Latest = "1.8.1.12",
                RolloutPercent = 80,
                MinimumUpdaterVersion = "1.8.1.9",
                Steps = new List<UpdatePolicyStep>
                {
                    new UpdatePolicyStep
                    {
                        Id = "bridge",
                        From = new UpdatePolicyVersionRange
                        {
                            MinInclusive = "1.8.1.9",
                            MaxExclusive = "1.8.1.11"
                        },
                        Target = "1.8.1.11",
                        Severity = "required",
                        TargetRuntime = "net10",
                        Deadline = issued.AddDays(7)
                    },
                    new UpdatePolicyStep
                    {
                        Id = "to-current",
                        From = new UpdatePolicyVersionRange
                        {
                            MinInclusive = "1.8.1.11",
                            MaxExclusive = "1.8.1.12"
                        },
                        Target = "1.8.1.12",
                        Severity = "optional",
                        TargetRuntime = "net10"
                    }
                },
                RevokedVersions = new List<string> { "1.8.1.10" },
                Packages = new Dictionary<string, UpdatePolicyPackage>(StringComparer.OrdinalIgnoreCase)
                {
                    ["1.8.1.11"] = new UpdatePolicyPackage
                    {
                        ReleaseTag = "1.8.1.11",
                        Manifest = "InkCanvasForClass.CE.1.8.1.11.manifest.json",
                        ManifestSha256 = new string('a', 64)
                    },
                    ["1.8.1.12"] = new UpdatePolicyPackage
                    {
                        ReleaseTag = "1.8.1.12",
                        Manifest = "InkCanvasForClass.CE.1.8.1.12.manifest.json",
                        ManifestSha256 = new string('b', 64)
                    }
                },
                DeviceOverrides = new Dictionary<string, UpdatePolicyDeviceOverride>(
                    StringComparer.OrdinalIgnoreCase)
                {
                    [UpdatePolicyEngine.HashDeviceId("Device-A")] = new UpdatePolicyDeviceOverride
                    {
                        Target = "1.8.1.12",
                        Severity = "critical",
                        Reason = "pinned",
                        TargetRuntime = "net10",
                        Deadline = issued.AddDays(2),
                        AllowDowngrade = false
                    }
                }
            };

            string json = PolicyJson.Serialize(document);
            Check(json.EndsWith("\n", StringComparison.Ordinal), "policy JSON must end with LF");
            Check(json.Contains("\"issuedAt\": \"2026-12-28T00:00:00Z\""),
                "timestamps must serialize as UTC Z strings");
            Check(UpdatePolicyEngine.TryParseAndValidate(
                    json,
                    "stable",
                    "net10",
                    out UpdatePolicyDocument parsed,
                    out string error),
                "round-tripped policy must validate: " + error);
            Check(parsed.DeviceOverrides.Count == 1 && parsed.Steps.Count == 2,
                "round-trip must preserve steps and overrides");
        }

        private static void TestDemoPolicies()
        {
            DemoDataState state = DemoData.Create();
            Check(state.PolicySnapshots.Count == 6, "demo should include six policy files");
            foreach (PolicyFileSnapshot snapshot in state.PolicySnapshots)
            {
                var editor = new PolicyEditorViewModel(snapshot.Descriptor, snapshot);
                Check(editor.IsValid,
                    snapshot.Descriptor.Path + " should be valid: " + editor.ValidationError);
                Check(!editor.IsDirty, snapshot.Descriptor.Path + " should start clean");
            }
        }

        private static void TestPolicyEditor()
        {
            DemoDataState state = DemoData.Create();
            PolicyFileSnapshot preview = state.PolicySnapshots.Single(snapshot =>
                snapshot.Descriptor.Path == "preview/net10.json");
            var editor = new PolicyEditorViewModel(preview.Descriptor, preview)
            {
                TestNowText = "2026-12-29T00:00:00Z",
                TestCurrentVersion = "1.8.1.9"
            };
            Check(editor.IsValid, "preview policy should validate");
            Check(editor.SimulationTargetText == "1.8.1.10-preview4",
                "the net10 bridge 1.8.1.9 should route to the first policy step");
            Check(editor.SimulationTone == "info",
                "optional update should use informational tone");
            Check(editor.SimulationRoute.Count == 2 &&
                  editor.SimulationRoute[0].TransitionText ==
                  "1.8.1.9 \u2192 1.8.1.10-preview4" &&
                  editor.SimulationRoute[1].ToVersion == "1.8.1.13-preview1",
                "simulator should show every policy hop through the latest preview");

            editor.TestCurrentVersion = "1.8.1.1";
            Check(editor.SimulationTargetText == "1.8.1.9" &&
                  editor.SimulationStatusLabel == Loc.Get("Decision_LegacyBridgeRequired") &&
                  editor.SimulationRoute.Count == 3 &&
                  editor.SimulationRoute[0].FromVersion == "1.8.1.1" &&
                  editor.SimulationRoute[0].ToVersion == "1.8.1.9" &&
                  editor.SimulationRoute[2].ToVersion == "1.8.1.13-preview1" &&
                  editor.SimulationRouteSummaryText.Contains(
                      "1.8.1.13-preview1",
                      StringComparison.Ordinal),
                "1.8.1.1 net10 clients should bridge to 1.8.1.9 and continue through preview policy");

            editor.TestCurrentVersion = "1.8.1.6";
            Check(editor.SimulationTargetText == "1.8.1.8" &&
                  editor.SimulationRoute.Count == 1 &&
                  editor.SimulationRouteSummaryText.Contains(
                      "net6",
                      StringComparison.Ordinal) &&
                  editor.SimulationRouteSummaryText.Contains(
                      "net10",
                      StringComparison.Ordinal),
                "net6 legacy clients should stop at the net6 bridge when simulating a net10 policy");

            editor.TestCurrentVersion = "1.8.1.8";
            Check(editor.SimulationTargetText == "—" &&
                  editor.SimulationRoute.Count == 0 &&
                  editor.SimulationStatusLabel == Loc.Get("Decision_RuntimeMismatch"),
                "the net6 bridge must not consume a net10 policy");

            editor.TestCurrentVersion = "1.8.1.10-preview4";
            Check(editor.SimulationTargetText == "1.8.1.13-preview1",
                "second range should route to the latest preview");

            editor.TestCurrentVersion = "1.8.1.13-preview1";
            Check(editor.SimulationTargetText == "—" && editor.SimulationTone == "success",
                "latest version should report up to date");

            editor.TestCurrentVersion = "1.8.1.9";
            editor.TestNowText = "2026-12-29T12:00:00Z";
            editor.Steps[0].DeadlineText = "2026-12-29T00:00:00Z";
            Check(editor.IsValid, "deadline should still be structurally valid");
            Check(editor.SimulationIsBlocking && editor.SimulationIsMandatory &&
                  editor.SimulationTone == "danger",
                "elapsed deadline must escalate effective severity to critical");

            editor.TestDeviceId = "Device-A";
            Check(editor.TestDeviceHash == UpdatePolicyEngine.HashDeviceId("Device-A"),
                "device id must map to the same hash as the app");
            editor.AddDeviceOverrideFromSimulator();
            Check(editor.IsValid, "simulator override should produce a valid document");
            Check(editor.IsDirty, "override change must mark policy dirty");

            editor.Steps[0].DeadlineText = "not-a-date";
            Check(!editor.IsValid && !string.IsNullOrWhiteSpace(editor.ValidationError),
                "invalid deadline must fail validation");
            Check(editor.JsonPreview.Contains("\"schemaVersion\": 1"),
                "JSON preview should still render a document");

            editor.Reload();
            Check(editor.IsValid && !editor.IsDirty,
                "reload must restore the original snapshot and clear dirty state");
        }

        private static void TestUpdateMigrationSimulation()
        {
            DemoDataState state = DemoData.Create();
            PolicyFileSnapshot stableNet6Snapshot = state.PolicySnapshots.Single(snapshot =>
                snapshot.Descriptor.Path == "stable/net6.json");
            PolicyFileSnapshot previewNet10Snapshot = state.PolicySnapshots.Single(snapshot =>
                snapshot.Descriptor.Path == "preview/net10.json");
            UpdatePolicyDocument stableNet6 =
                PolicyJson.Deserialize(stableNet6Snapshot.Json);
            UpdatePolicyDocument previewNet10 =
                PolicyJson.Deserialize(previewNet10Snapshot.Json);
            DateTimeOffset now = new DateTimeOffset(
                2026,
                12,
                29,
                0,
                0,
                0,
                TimeSpan.Zero);

            UpdateSimulationPlan stableNet6Route = UpdateMigrationSimulator.Simulate(
                stableNet6,
                "1.8.1.0",
                UpdateChannel.Release,
                "net6",
                null,
                now,
                "stable");
            Check(stableNet6Route.RequiresLegacyBridge &&
                  stableNet6Route.RuntimeTrack == "net6" &&
                  stableNet6Route.Hops.Count == 2 &&
                  stableNet6Route.Hops[0].ToVersion == "1.8.1.8" &&
                  stableNet6Route.Hops[1].ToVersion == "1.8.1.12" &&
                  stableNet6Route.FinalVersion == "1.8.1.12" &&
                  stableNet6Route.TerminalDecision.Status == UpdatePolicyDecisionStatus.UpToDate,
                "1.8.1.0 net6 should bridge to 1.8.1.8 and continue through stable net6 policy");

            UpdateSimulationPlan mismatchedStable = UpdateMigrationSimulator.Simulate(
                stableNet6,
                "1.8.1.1",
                UpdateChannel.Release,
                "net6",
                null,
                now,
                "stable");
            Check(mismatchedStable.RequiresLegacyBridge &&
                  mismatchedStable.TrackMismatch &&
                  mismatchedStable.RuntimeTrack == "net10" &&
                  mismatchedStable.Hops.Count == 1 &&
                  mismatchedStable.Hops[0].ToVersion == "1.8.1.9" &&
                  mismatchedStable.TerminalDecision == null,
                "1.8.1.1 net10 should bridge to 1.8.1.9 and stop before net6 policy");

            UpdateSimulationPlan previewRoute = UpdateMigrationSimulator.Simulate(
                previewNet10,
                "1.8.1.1",
                UpdateChannel.Preview,
                "net10",
                null,
                now,
                "preview");
            Check(previewRoute.RequiresLegacyBridge &&
                  !previewRoute.TrackMismatch &&
                  previewRoute.Hops.Count == 3 &&
                  previewRoute.Hops[0].ToVersion == "1.8.1.9" &&
                  previewRoute.Hops[1].ToVersion == "1.8.1.10-preview4" &&
                  previewRoute.Hops[2].ToVersion == "1.8.1.13-preview1" &&
                  previewRoute.FinalVersion == "1.8.1.13-preview1" &&
                  previewRoute.TerminalDecision.Status == UpdatePolicyDecisionStatus.UpToDate,
                "1.8.1.1 net10 preview should simulate bridge plus every policy hop");

            UpdateSimulationPlan net6OnNet10 = UpdateMigrationSimulator.Simulate(
                previewNet10,
                "1.8.1.6",
                UpdateChannel.Preview,
                "net10",
                null,
                now,
                "preview");
            Check(net6OnNet10.RequiresLegacyBridge &&
                  net6OnNet10.TrackMismatch &&
                  net6OnNet10.Hops.Count == 1 &&
                  net6OnNet10.Hops[0].ToVersion == "1.8.1.8",
                "1.8.1.6 net6 should not enter preview net10 policy");

            UpdateSimulationPlan bridgeMismatch = UpdateMigrationSimulator.Simulate(
                previewNet10,
                "1.8.1.8",
                UpdateChannel.Preview,
                "net10",
                null,
                now,
                "preview");
            Check(!bridgeMismatch.RequiresLegacyBridge &&
                  bridgeMismatch.TrackMismatch &&
                  bridgeMismatch.Hops.Count == 0 &&
                  bridgeMismatch.RuntimeTrack == "net6",
                "the 1.8.1.8 bridge must be treated as net6 rather than net10");

            UpdateSimulationPlan bridgePreview = UpdateMigrationSimulator.Simulate(
                previewNet10,
                "1.8.1.9",
                UpdateChannel.Preview,
                "net10",
                null,
                now,
                "preview");
            Check(!bridgePreview.RequiresLegacyBridge &&
                  !bridgePreview.TrackMismatch &&
                  bridgePreview.Hops.Count == 2 &&
                  bridgePreview.FinalVersion == "1.8.1.13-preview1",
                "1.8.1.9 should enter preview net10 policy directly");
        }

        private static void TestReleaseLaunchPlans()
        {
            var context = new ReleaseLaunchContext
            {
                Net10Branch = new GitHubBranch
                {
                    Name = "net10",
                    Commit = new GitHubBranchCommit
                    {
                        Sha = "1234567890abcdef",
                        Commit = new GitHubCommitDetail { Message = "latest net10" }
                    }
                },
                Net6Branch = new GitHubBranch
                {
                    Name = "net6",
                    Commit = new GitHubBranchCommit
                    {
                        Sha = "abcdef1234567890",
                        Commit = new GitHubCommitDetail { Message = "latest net6" }
                    }
                }
            };

            var preview = new ReleaseLaunchRequest
            {
                Route = ReleaseRoute.PreviewTag,
                Version = "1.8.1.14-preview2"
            };
            Check(ReleaseLaunchService.ValidateRequest(preview, context) == null,
                "valid preview tag should pass request validation");
            Check(ReleaseLaunchService.UsesTagRoute(preview.Route),
                "preview route must create a tag");

            var wrongSuffix = new ReleaseLaunchRequest
            {
                Route = ReleaseRoute.BetaTag,
                Version = "1.8.1.14-preview2"
            };
            Check(ReleaseLaunchService.ValidateRequest(wrongSuffix, context) != null,
                "beta route must reject a preview suffix");

            var stableNet10 = new ReleaseLaunchRequest
            {
                Route = ReleaseRoute.StableNet10,
                Version = "1.8.1.14",
                Draft = true,
                Severity = "required"
            };
            Check(ReleaseLaunchService.ValidateRequest(stableNet10, context) == null,
                "stable net10 workflow request should validate");
            WorkflowDispatchPlan net10Plan = ReleaseLaunchService.BuildWorkflowPlan(stableNet10);
            Check(net10Plan.Branch == "net10" &&
                  net10Plan.Inputs["release_channel"] == "stable" &&
                  net10Plan.Inputs["release_scope"] == "net10-only" &&
                  net10Plan.Inputs["draft"] == "true" &&
                  net10Plan.Inputs["policy_severity"] == "required" &&
                  !net10Plan.Inputs.ContainsKey("mirror_version"),
                "net10 workflow inputs must match the runbook");

            var stableNet6 = new ReleaseLaunchRequest
            {
                Route = ReleaseRoute.StableNet6,
                Version = "1.8.1.15",
                Draft = false,
                Severity = "optional"
            };
            WorkflowDispatchPlan net6Plan = ReleaseLaunchService.BuildWorkflowPlan(stableNet6);
            Check(net6Plan.Branch == "net6" &&
                  net6Plan.Inputs["release_scope"] == "net6-only" &&
                  net6Plan.Inputs["mirror_version"] == string.Empty &&
                  !net6Plan.Inputs.ContainsKey("release_channel") &&
                  !net6Plan.Inputs.ContainsKey("policy_severity"),
                "net6 workflow inputs must match the net6 workflow surface");

            var jointDraft = new ReleaseLaunchRequest
            {
                Route = ReleaseRoute.JointStableDraft,
                Version = "1.8.1.16",
                Severity = "optional"
            };
            WorkflowDispatchPlan jointDraftPlan = ReleaseLaunchService.BuildWorkflowPlan(jointDraft);
            Check(jointDraftPlan.Branch == "net6" &&
                  jointDraftPlan.Inputs["release_scope"] == "both" &&
                  jointDraftPlan.Inputs["draft"] == "true" &&
                  jointDraftPlan.Inputs["mirror_version"] == string.Empty,
                "joint draft must use net6 workflow with scope both and draft true");

            var jointPublish = new ReleaseLaunchRequest
            {
                Route = ReleaseRoute.JointStablePublishTag,
                Version = "1.8.1.16"
            };
            Check(ReleaseLaunchService.ValidateRequest(jointPublish, context) == null,
                "joint publish tag should use net10 branch head");
            Check(ReleaseLaunchService.UsesTagRoute(jointPublish.Route),
                "joint publish must create a source tag");
        }

        private static void TestVersionSuggestions()
        {
            var releases = new List<GitHubRelease>
            {
                new GitHubRelease { TagName = "1.8.1.13-preview1" },
                new GitHubRelease { TagName = "1.8.1.12" }
            };
            var tags = new List<GitHubTag>
            {
                new GitHubTag { Name = "1.8.1.13-beta2" },
                new GitHubTag { Name = "1.8.1.12-net6" }
            };
            Check(ReleaseVersionHelper.SuggestPreReleaseVersion(releases, tags, "preview") ==
                  "1.8.1.13-preview3",
                "preview and beta should share a sequence for the same base version");
            Check(ReleaseVersionHelper.SuggestStableVersion(releases, tags) == "1.8.1.13",
                "missing stable release for the highest base should be suggested");
            releases.Add(new GitHubRelease { TagName = "1.8.1.13" });
            Check(ReleaseVersionHelper.SuggestStableVersion(releases, tags) == "1.8.1.14",
                "existing stable release should advance the revision part");
        }

        private static void TestReleaseNotesRenderer()
        {
            Exception failure = null;
            int blockCount = 0;
            var thread = new Thread(() =>
            {
                try
                {
                    FlowDocument document = ReleaseNotesRenderer.Render(
                        "<!-- hidden -->\n# 标题\n\n- 项目 **加粗**\n\n`code`\n\n```\nfenced\n```");
                    blockCount = document.Blocks.Count;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
            Check(failure == null, "release notes renderer threw: " + failure);
            Check(blockCount >= 4, "release notes renderer should emit multiple blocks");
        }

        private static void TestResourceParity()
        {
            string root = FindRepositoryRoot();
            string directory = Path.Combine(
                root,
                "tools",
                "InkCanvas.ReleaseManager",
                "Properties");
            string[] files =
            {
                Path.Combine(directory, "ReleaseManagerStrings.resx"),
                Path.Combine(directory, "ReleaseManagerStrings.en-US.resx"),
                Path.Combine(directory, "ReleaseManagerStrings.zh-ME.resx")
            };
            string[][] keys = files
                .Select(path => XDocument.Load(path)
                    .Root
                    .Elements("data")
                    .Select(element => (string)element.Attribute("name"))
                    .ToArray())
                .ToArray();
            Check(keys[0].Length >= 200, "neutral resource should contain the full UI vocabulary");
            Check(keys[0].SequenceEqual(keys[1]) && keys[0].SequenceEqual(keys[2]),
                "default, en-US, and zh-ME resource keys must match exactly");
        }

        private static void TestCredentialStore()
        {
            string target = "InkCanvas.ReleaseManager.Tests/" + Guid.NewGuid().ToString("N");
            var store = new CredentialStore(target);
            bool written = store.WriteToken("test-token-value");
            if (!written)
            {
                Console.WriteLine("SKIP credential manager unavailable in this session");
                return;
            }
            try
            {
                Check(store.TryReadToken(out string token) && token == "test-token-value",
                    "credential manager should round-trip the token");
            }
            finally
            {
                store.DeleteToken();
            }
            Check(!store.TryReadToken(out _), "credential manager entry should be deleted");
        }

        private static void TestLoopbackCallbackServer()
        {
            int port = GetFreePort();
            var completion =
                new TaskCompletionSource<LoopbackHttpRequest>(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            using var server = new LoopbackHttpServer(
                port,
                request =>
                {
                    completion.TrySetResult(request);
                    return LoopbackHttpResponse.Html("callback-ok", stopServer: true);
                },
                CancellationToken.None);
            using var client = new HttpClient();
            string body = client.GetStringAsync(
                    "http://127.0.0.1:" + port + "/callback?code=abc&state=xyz")
                .GetAwaiter()
                .GetResult();
            LoopbackHttpRequest received = completion.Task.WaitAsync(TimeSpan.FromSeconds(5))
                .GetAwaiter()
                .GetResult();
            Check(body == "callback-ok", "loopback server should return the callback page");
            Check(received.Method == "GET" &&
                  received.Target.Contains("code=abc", StringComparison.Ordinal),
                "loopback server should capture the complete callback target");
        }

        private static void TestDeveloperPlatformClient()
        {
            int port = GetFreePort();
            string baseUrl = "http://127.0.0.1:" + port + "/api";
            int statsAttempts = 0;
            string refreshBody = null;
            string statsTarget = null;
            using var server = new LoopbackHttpServer(
                port,
                request =>
                {
                    string target = request.Target ?? string.Empty;
                    if (target.StartsWith("/api/accounts/token/refresh/", StringComparison.Ordinal) &&
                        request.Method == "POST")
                    {
                        refreshBody = request.Body;
                        return JsonResponse("{\"access\":\"fresh-token\",\"refresh\":\"rotated-token\"}");
                    }
                    if (target.StartsWith("/api/telemetry/data/stats/", StringComparison.Ordinal))
                    {
                        statsAttempts++;
                        statsTarget = target;
                        if (!request.Headers.TryGetValue("Authorization", out string auth) ||
                            auth != "Bearer fresh-token")
                        {
                            return new LoopbackHttpResponse
                            {
                                StatusCode = 401,
                                ReasonPhrase = "Unauthorized",
                                ContentType = "application/json",
                                Body = "{\"detail\":\"expired\"}"
                            };
                        }
                        return JsonResponse(
                            "{\"total_count\":1234,\"unique_devices\":56," +
                            "\"version_distribution\":[{\"version\":\"1.8.1.12\",\"count\":30},{\"version\":\"1.8.1.13-preview1\",\"count\":26}]," +
                            "\"environment_distribution\":[{\"environment\":\"prod\",\"count\":50},{\"environment\":\"dev\",\"count\":6}]," +
                            "\"os_distribution\":[]," +
                            "\"daily_activity\":[{\"day\":\"2026-12-28\",\"count\":0},{\"day\":\"2026-12-29\",\"count\":5}]," +
                            "\"custom_metrics\":[" +
                            "{\"id\":11,\"label\":\"os\",\"value\":[{\"value\":\"Windows 11\",\"count\":40},{\"value\":\"Windows 10\",\"count\":16}]}," +
                            "{\"id\":12,\"label\":\"channel\",\"value\":[{\"value\":\"Release\",\"count\":33},{\"value\":\"Beta\",\"count\":15},{\"value\":\"Preview\",\"count\":8}]}]}");
                    }
                    if (target.StartsWith("/api/telemetry/issues/", StringComparison.Ordinal))
                    {
                        if (target.EndsWith("/logs/", StringComparison.Ordinal))
                        {
                            return JsonResponse(
                                "[{\"id\":\"log-1\",\"data_type\":\"log\",\"version\":\"1.8.1.9\",\"environment\":\"prod\",\"device_id\":\"\",\"timestamp\":\"2026-12-31T00:05:00Z\",\"content\":{\"id\":\"issue-device\",\"crash_file\":{\"content\":\"line1\\r\\nline2\"}}}]");
                        }
                        return JsonResponse(
                            "{\"results\":[{\"id\":\"issue-1\",\"title\":\"Crash in camera handoff\",\"fingerprint\":\"fp-1\",\"priority\":\"high\",\"status\":\"open\",\"count\":7,\"affected_users_count\":3,\"last_seen\":\"2026-12-31T00:00:00Z\",\"sample_content\":{\"has_crash_log\":true,\"crash_file\":{\"content\":\"boom\"}}}]}");
                    }
                    if (target.StartsWith("/api/telemetry/data/", StringComparison.Ordinal))
                    {
                        return JsonResponse(
                            "{\"results\":[{\"id\":\"row-1\",\"data_type\":\"trace\",\"version\":\"1.8.1.12\",\"environment\":\"prod\",\"device_id\":\"\",\"timestamp\":\"2026-12-31T00:10:00Z\",\"content\":{\"id\":\"dev-trace\",\"ok\":true}}]}");
                    }
                    if (target.StartsWith("/api/announcement/client/announcements/", StringComparison.Ordinal))
                    {
                        return JsonResponse(
                            "[{\"id\":\"a1\",\"software_name\":\"ICC-CE\",\"announcement_type\":\"update\",\"title\":{\"zh-CN\":\"更新公告\",\"en-US\":\"Update notice\"},\"content\":\"hello\",\"status\":\"published\",\"published_at\":\"2026-12-31T01:00:00Z\",\"priority\":10}]");
                    }
                    return LoopbackHttpResponse.Text("Not found", 404);
                },
                CancellationToken.None);

            var client = new DeveloperPlatformClient(baseUrl);
            client.SetCredentials("expired-token", "refresh-token-1");
            DeveloperTelemetryStats stats = client.GetTelemetryStatsAsync(
                    "7ee6a502",
                    version: "1.8.1.12",
                    dataType: "trace")
                .GetAwaiter()
                .GetResult();
            Check(statsAttempts == 2, "401 should trigger one refresh and one retry");
            Check(statsTarget != null &&
                  statsTarget.Contains("version=1.8.1.12", StringComparison.Ordinal) &&
                  statsTarget.Contains("data_type=trace", StringComparison.Ordinal),
                "telemetry stats should send version and data type filters");
            Check(refreshBody != null && refreshBody.Contains("refresh-token-1", StringComparison.Ordinal),
                "refresh request should carry the stored refresh token");
            Check(client.AccessToken == "fresh-token" && client.RefreshToken == "rotated-token",
                "rotated tokens should be retained");
            Check(stats.TotalCount == 1234 && stats.UniqueDevices == 56,
                "telemetry totals should parse");
            Check(stats.ActivityWindowStart.HasValue &&
                  stats.ActivityWindowStart.Value.UtcDateTime ==
                  new DateTime(2026, 12, 29, 0, 0, 0, DateTimeKind.Utc),
                "activity window start should use the earliest non-zero day");
            Check(stats.VersionDistribution.Count == 2 &&
                  stats.VersionDistribution[0].Label == "1.8.1.12" &&
                  Math.Abs(stats.VersionDistribution[0].SharePercent - 53.571) < 0.05,
                "version distribution should compute shares");
            Check(stats.ChannelDistribution.Count == 3 &&
                  stats.ChannelDistribution[0].Label == "Release" &&
                  stats.ChannelDistribution[0].NumericValue == 33,
                "update channel custom metric should parse");
            Check(stats.OsDistribution.Count == 2 &&
                  stats.OsDistribution[0].Label == "Windows 11" &&
                  stats.OsDistribution[0].NumericValue == 40,
                "OS custom metric should populate the OS distribution fallback");

            List<DeveloperTelemetryIssue> issues = client.GetTelemetryIssuesAsync("7ee6a502")
                .GetAwaiter()
                .GetResult();
            Check(issues.Count == 1 &&
                  issues[0].Count == 7 &&
                  issues[0].AffectedUsersCount == 3 &&
                  issues[0].Fingerprint == "fp-1" &&
                  issues[0].SampleContent.Contains("\"content\":\"boom\"", StringComparison.Ordinal),
                "telemetry issues should parse sample content and fingerprints");

            List<DeveloperTelemetryDataRow> issueLogs =
                client.GetTelemetryIssueLogsAsync("issue-1")
                    .GetAwaiter()
                    .GetResult();
            Check(issueLogs.Count == 1 &&
                  issueLogs[0].DataType == "log" &&
                  issueLogs[0].DeviceId == "issue-device" &&
                  issueLogs[0].Content.Contains("line1", StringComparison.Ordinal),
                "issue logs should parse full crash content and device fallback");

            List<DeveloperTelemetryDataRow> rows = client.GetRecentTelemetryAsync("7ee6a502")
                .GetAwaiter()
                .GetResult();
            Check(rows.Count == 1 && rows[0].DataType == "trace" &&
                  rows[0].DeviceId == "dev-trace" &&
                  rows[0].ContentPreview.Contains("\"ok\":true", StringComparison.Ordinal),
                "recent telemetry rows should parse and fall back to content device id");

            List<DeveloperAnnouncement> announcements =
                client.GetPublishedAnnouncementsAsync("announcement-token")
                    .GetAwaiter()
                    .GetResult();
            Check(announcements.Count == 1 &&
                  !string.IsNullOrWhiteSpace(announcements[0].Title) &&
                  announcements[0].AnnouncementType == "update",
                "public announcements should parse localized content");
        }

        private static void TestTelemetryTracePagination()
        {
            int port = GetFreePort();
            string baseUrl = "http://127.0.0.1:" + port + "/api";
            var requestedTargets = new List<string>();
            using var server = new LoopbackHttpServer(
                port,
                request =>
                {
                    string target = request.Target ?? string.Empty;
                    requestedTargets.Add(target);
                    if (!target.StartsWith("/api/telemetry/data/", StringComparison.Ordinal))
                        return LoopbackHttpResponse.Text("Not found", 404);
                    if (target.Contains("page=1", StringComparison.Ordinal))
                    {
                        return JsonResponse(
                            "{\"count\":3,\"results\":[" +
                            "{\"id\":1,\"version\":\"1.8.1.12\",\"timestamp\":\"2026-12-31T23:00:00Z\",\"device_id\":\"\",\"content\":{\"id\":\"dev-a\",\"update_channel\":\"Release\",\"os\":\"Windows 11\"}}," +
                            "{\"id\":2,\"version\":\"1.8.1.12\",\"timestamp\":\"2026-12-30T23:00:00Z\",\"device_id\":\"dev-b\",\"content\":{\"id\":\"dev-b\",\"update_channel\":\"Beta\",\"os\":\"Windows10\"}}]}");
                    }
                    return JsonResponse(
                        "{\"count\":3,\"results\":[" +
                        "{\"id\":3,\"version\":\"1.8.1.12\",\"timestamp\":\"2026-12-29T23:00:00Z\",\"device_id\":\"\",\"content\":{\"id\":\"dev-a\",\"update_channel\":\"Release\",\"os\":\"Windows 11\"}}]}");
                },
                CancellationToken.None);

            var client = new DeveloperPlatformClient(baseUrl);
            client.SetCredentials("fresh-token", string.Empty);
            List<DeveloperTelemetryTraceRecord> records =
                client.GetTelemetryTraceRecordsAsync("7ee6a502", "1.8.1.12", pageSize: 2)
                    .GetAwaiter()
                    .GetResult();
            Check(records.Count == 3,
                "trace reader should follow the API count across pages");
            Check(requestedTargets.Count == 2 &&
                  requestedTargets[0].Contains("page=1", StringComparison.Ordinal) &&
                  requestedTargets[1].Contains("page=2", StringComparison.Ordinal),
                "trace reader should request each page sequentially");
            Check(records[0].DeviceId == "dev-a" &&
                  records[0].Channel == "Release" &&
                  records[0].OperatingSystem == "Windows 11" &&
                  records[0].Timestamp.HasValue &&
                  records[1].DeviceId == "dev-b" &&
                  records[1].OperatingSystem == "Windows10",
                "trace reader should extract device id, channel, and OS from content");

            List<DeveloperTelemetryTraceRecord> recentRecords =
                client.GetTelemetryTraceRecordsAsync(
                        "7ee6a502",
                        "1.8.1.12",
                        pageSize: 2,
                        cutoffUtc: new DateTimeOffset(
                            2026,
                            12,
                            31,
                            0,
                            0,
                            0,
                            TimeSpan.Zero))
                    .GetAwaiter()
                    .GetResult();
            Check(recentRecords.Count == 1 &&
                  requestedTargets.Count == 3 &&
                  requestedTargets[2].Contains("page=1", StringComparison.Ordinal),
                "trace reader should stop at the activity window cutoff without fetching older pages");
        }

        private static void TestTelemetryTraceAggregation()
        {
            DateTimeOffset day = new DateTimeOffset(
                2026,
                12,
                31,
                0,
                0,
                0,
                TimeSpan.Zero);
            TelemetryTraceAggregate aggregate = TelemetryTraceAggregator.Aggregate(new[]
            {
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.12",
                    Channel = "Release",
                    DeviceId = "dev-a",
                    OperatingSystem = "Windows11",
                    Timestamp = day
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.12",
                    Channel = "Release",
                    DeviceId = "dev-a",
                    OperatingSystem = "Windows 11",
                    Timestamp = day.AddDays(1)
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.12",
                    Channel = "Release",
                    DeviceId = "dev-b",
                    OperatingSystem = "Windows 11",
                    Timestamp = day.AddDays(1)
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.14-beta1",
                    Channel = "Beta",
                    DeviceId = "dev-a",
                    OperatingSystem = "Windows 11",
                    Timestamp = day.AddDays(2)
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.13-preview1",
                    Channel = "Preview",
                    DeviceId = "dev-a",
                    OperatingSystem = "Windows10",
                    Timestamp = day.AddDays(3)
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.13-preview1",
                    Channel = "Preview",
                    DeviceId = string.Empty,
                    OperatingSystem = "Windows 10",
                    Timestamp = day.AddDays(3)
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.12",
                    Channel = "Release",
                    DeviceId = "dev-c",
                    OperatingSystem = "Windows 10",
                    Timestamp = day
                },
                new DeveloperTelemetryTraceRecord
                {
                    Version = "1.8.1.14-beta1",
                    Channel = "Beta",
                    DeviceId = "dev-c",
                    OperatingSystem = "Windows 10",
                    Timestamp = day.AddDays(2).AddHours(-12)
                }
            });

            Check(aggregate.ReportCount == 8 && aggregate.UniqueDeviceCount == 3,
                "aggregate reports must stay separate from deduplicated device counts");
            Check(aggregate.Channels["stable"].ReportCount == 4 &&
                  aggregate.Channels["beta"].ReportCount == 2 &&
                  aggregate.Channels["preview"].ReportCount == 2,
                "channel report counts should include every report");
            Check(aggregate.GetLatestChannelDeviceCount("stable") == 1 &&
                  aggregate.GetLatestChannelDeviceCount("beta") == 1 &&
                  aggregate.GetLatestChannelDeviceCount("preview") == 1,
                "channel headcounts should assign each device to its latest trace channel");
            TelemetryChannelSwitchSummary channelSwitches =
                aggregate.GetChannelSwitchSummary();
            Check(channelSwitches.SwitcherCount == 2 &&
                  channelSwitches.LatestTransitions["stable>beta"] == 1 &&
                  channelSwitches.LatestTransitions["beta>preview"] == 1,
                "channel switching should count devices and their latest transition");
            Check(aggregate.OperatingSystems["Windows 11"].UniqueDeviceCount == 2 &&
                  aggregate.OperatingSystems["Windows 11"].ReportCount == 4 &&
                  aggregate.OperatingSystems["Windows 10"].UniqueDeviceCount == 2 &&
                  aggregate.OperatingSystems["Windows 10"].ReportCount == 4,
                "Windows groups should normalize spacing and deduplicate devices");
            Check(aggregate.Versions["1.8.1.12"].UniqueDeviceCount == 3 &&
                  aggregate.Versions["1.8.1.12"].ReportCount == 4 &&
                  aggregate.Versions["1.8.1.14-beta1"].UniqueDeviceCount == 2 &&
                  aggregate.Versions["1.8.1.14-beta1"].ReportCount == 2 &&
                  aggregate.Versions["1.8.1.13-preview1"].UniqueDeviceCount == 1 &&
                  aggregate.Versions["1.8.1.13-preview1"].ReportCount == 2,
                "version groups should deduplicate repeated reports from one device");
        }

        private static void TestTelemetryDetailFormatting()
        {
            string longJson =
                "{\"id\":\"dev-trace\",\"telemetry_level\":\"Basic\"," +
                "\"update_channel\":\"Preview\",\"description\":\"测试 第一行\\r\\n第二行\\n第三行 " +
                new string('x', 240) +
                "\",\"nested\":{\"ok\":true}}";
            var row = new DeveloperTelemetryDataRow
            {
                DataType = "trace",
                Version = "1.8.1.13-preview1",
                Environment = "prod",
                DeviceId = "dev-trace",
                Timestamp = new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
                Content = longJson,
                ContentPreview = longJson
            };
            var viewModel = new TelemetryDataRowViewModel(row);
            Check(viewModel.HasDetails &&
                  viewModel.ContentPreview.Length <= 180 &&
                  viewModel.ContentPreview.EndsWith("…", StringComparison.Ordinal),
                "long telemetry content should be truncated to a compact preview");
            Check(viewModel.FullContent.Contains("\n", StringComparison.Ordinal) &&
                  viewModel.FullContent.Contains("\"description\"", StringComparison.Ordinal) &&
                  viewModel.FullContent.Contains("测试", StringComparison.Ordinal) &&
                  !viewModel.FullContent.Contains("\\r\\n", StringComparison.Ordinal) &&
                  !viewModel.FullContent.Contains("\\n", StringComparison.Ordinal) &&
                  viewModel.FullContent.Contains("第一行", StringComparison.Ordinal) &&
                  viewModel.FullContent.Contains("第二行", StringComparison.Ordinal) &&
                  viewModel.FullContent.Contains("第三行", StringComparison.Ordinal) &&
                  viewModel.FullContent.Contains(new string('x', 240), StringComparison.Ordinal),
                "detail content should preserve the complete payload and decode Unicode and line breaks");

            var shortViewModel = new TelemetryDataRowViewModel(new DeveloperTelemetryDataRow
            {
                DataType = "log",
                Content = "{\"ok\":true}"
            });
            Check(!shortViewModel.HasDetails &&
                  shortViewModel.FullContent.Contains("\"ok\": true", StringComparison.Ordinal),
                "short telemetry content should stay compact without a details button");
        }

        private static void TestRecentTelemetryPagingAndFilters()
        {
            int port = GetFreePort();
            string baseUrl = "http://127.0.0.1:" + port + "/api";
            var requestedTargets = new List<string>();
            using var server = new LoopbackHttpServer(
                port,
                request =>
                {
                    string target = request.Target ?? string.Empty;
                    requestedTargets.Add(target);
                    if (!target.StartsWith("/api/telemetry/data/", StringComparison.Ordinal))
                        return LoopbackHttpResponse.Text("Not found", 404);
                    bool olderPage = target.Contains("page=6", StringComparison.Ordinal);
                    bool secondPage = target.Contains("page=2", StringComparison.Ordinal);
                    int start = olderPage ? 6000 : secondPage ? 100 : 0;
                    int count = secondPage ? 50 : 100;
                    long total = olderPage ? 82_579 : 150;
                    string rows = string.Join(
                        ",",
                        Enumerable.Range(start, count).Select(index =>
                            "{\"id\":" + index +
                            ",\"data_type\":\"trace\",\"version\":\"1.8.1.13-preview1\"," +
                            "\"environment\":\"prod\",\"device_id\":\"dev-" + index +
                            "\",\"timestamp\":\"2026-12-31T23:00:00Z\"," +
                            "\"content\":{\"id\":\"dev-" + index + "\",\"ok\":true}}"));
                    return JsonResponse(
                        "{\"count\":" + total + ",\"results\":[" + rows + "]}");
                },
                CancellationToken.None);

            var client = new DeveloperPlatformClient(baseUrl);
            client.SetCredentials("fresh-token", string.Empty);
            List<DeveloperTelemetryDataRow> rows = client.GetRecentTelemetryAsync(
                    "7ee6a502",
                    pageSize: 150)
                .GetAwaiter()
                .GetResult();
            Check(rows.Count == 150 &&
                  requestedTargets.Count == 2 &&
                  requestedTargets[0].Contains("page=1", StringComparison.Ordinal) &&
                  requestedTargets[0].Contains("page_size=100", StringComparison.Ordinal) &&
                  requestedTargets[1].Contains("page=2", StringComparison.Ordinal) &&
                  requestedTargets[1].Contains("page_size=50", StringComparison.Ordinal),
                "recent telemetry should paginate up to the requested 500-row limit");
            Check(rows[0].Id == "0" && rows[149].Id == "149" &&
                  rows[149].DeviceId == "dev-149",
                "paginated recent telemetry should preserve order and device extraction");

            DeveloperTelemetryDataBatch filteredBatch = client.GetRecentTelemetryBatchAsync(
                    "7ee6a502",
                    limit: 100,
                    startPage: 6,
                    dataType: "trace",
                    version: "1.8.1.13-preview1",
                    environment: "prod",
                    search: "Device-A1")
                .GetAwaiter()
                .GetResult();
            string filteredTarget = requestedTargets[requestedTargets.Count - 1];
            Check(filteredBatch.TotalCount == 82_579 &&
                  filteredBatch.Items.Count == 100 &&
                  filteredBatch.NextPage == 7 &&
                  filteredTarget.Contains("page=6", StringComparison.Ordinal) &&
                  filteredTarget.Contains("data_type=trace", StringComparison.Ordinal) &&
                  filteredTarget.Contains("version=1.8.1.13-preview1", StringComparison.Ordinal) &&
                  filteredTarget.Contains("environment=prod", StringComparison.Ordinal) &&
                  filteredTarget.Contains("search=Device-A1", StringComparison.Ordinal),
                "platform filtering should send supported filters and continue older pages");

            DateTimeOffset now = new DateTimeOffset(
                2027,
                1,
                1,
                12,
                0,
                0,
                TimeSpan.Zero);
            var recentTrace = new TelemetryDataRowViewModel(new DeveloperTelemetryDataRow
            {
                DataType = "trace",
                Version = "1.8.1.13-preview1",
                Environment = "prod",
                DeviceId = "Device-A1",
                OperatingSystem = "Windows 11",
                Timestamp = now.AddMinutes(-20),
                Content = "{\"message\":\"needle\"}"
            });
            var olderLog = new TelemetryDataRowViewModel(new DeveloperTelemetryDataRow
            {
                DataType = "log",
                Version = "1.8.1.9",
                Environment = "dev",
                DeviceId = string.Empty,
                OperatingSystem = "Windows 10",
                Timestamp = now.AddHours(-2),
                Content = "{\"crash_file\":{\"content\":\"needle\"}}"
            });
            Check(MainViewModel.MatchesRecentTelemetryFilter(
                      recentTrace,
                      "device-a",
                      "1h",
                      "trace",
                      "1.8.1.13-preview1",
                      "prod",
                      "windows 11",
                      now),
                "device ID search should be case-insensitive and combine with all filters");
            Check(!MainViewModel.MatchesRecentTelemetryFilter(
                      olderLog,
                      string.Empty,
                      "1h",
                      string.Empty,
                      string.Empty,
                      string.Empty,
                      string.Empty,
                      now),
                "time range should exclude older records");
            Check(MainViewModel.MatchesRecentTelemetryFilter(
                      olderLog,
                      "needle",
                      "6h",
                      "log",
                      "1.8.1.9",
                      "dev",
                      "windows 10",
                      now),
                "keyword and exact type/version/environment filters should match");
            Check(!MainViewModel.MatchesRecentTelemetryFilter(
                      recentTrace,
                      string.Empty,
                      "all",
                      "log",
                      string.Empty,
                      string.Empty,
                      "windows 11",
                      now),
                "data type filter should exclude other data types");
            Check(!MainViewModel.MatchesRecentTelemetryFilter(
                      recentTrace,
                      string.Empty,
                      "all",
                      string.Empty,
                      string.Empty,
                      string.Empty,
                      "Windows 10",
                      now),
                "Windows version filter should exclude other operating systems");
        }

        private static void TestTelemetryHistoryCache()
        {
            int port = GetFreePort();
            string baseUrl = "http://127.0.0.1:" + port + "/api";
            string cacheRoot = Path.Combine(
                Path.GetTempPath(),
                "InkCanvas.ReleaseManager.CacheTests",
                Guid.NewGuid().ToString("N"));
            bool hasNewRecords = false;
            int requestCount = 0;
            using var server = new LoopbackHttpServer(
                port,
                request =>
                {
                    requestCount++;
                    string target = request.Target ?? string.Empty;
                    if (!target.StartsWith("/api/telemetry/data/", StringComparison.Ordinal))
                        return LoopbackHttpResponse.Text("Not found", 404);
                    int page = ReadQueryInt(target, "page", 1);
                    int pageSize = ReadQueryInt(target, "page_size", 100);
                    int total = hasNewRecords ? 252 : 250;
                    var ids = new List<int>();
                    if (hasNewRecords)
                    {
                        ids.Add(1001);
                        ids.Add(1000);
                    }
                    for (int id = 249; id >= 0; id--)
                        ids.Add(id);
                    int offset = (page - 1) * pageSize;
                    if (offset >= ids.Count)
                    {
                        return new LoopbackHttpResponse
                        {
                            StatusCode = 404,
                            ReasonPhrase = "Not Found",
                            ContentType = "application/json",
                            Body = "{\"detail\":\"invalid page\"}"
                        };
                    }
                    var rows = new List<string>();
                    for (int index = offset;
                         index < Math.Min(ids.Count, offset + pageSize);
                         index++)
                    {
                        int id = ids[index];
                        DateTimeOffset baseTime = new DateTimeOffset(
                                2027,
                                1,
                                1,
                                0,
                                0,
                                0,
                                TimeSpan.Zero)
                            ;
                        DateTimeOffset recordTime = id >= 1000
                            ? baseTime.AddMinutes(-(1001 - id))
                            : baseTime.AddMinutes(-10 - (249 - id));
                        string timestamp = recordTime.ToString(
                            "O",
                            CultureInfo.InvariantCulture);
                        rows.Add(
                            "{\"id\":" + id +
                            ",\"data_type\":\"trace\",\"version\":\"1.8.1.13\"," +
                            "\"environment\":\"prod\",\"device_id\":\"\"," +
                            "\"timestamp\":\"" + timestamp + "\"," +
                            "\"content\":{\"id\":\"dev-" + id +
                            "\",\"update_channel\":\"Preview\",\"os\":\"Windows 11\"}}");
                    }
                    bool hasNext = offset + pageSize < total;
                    string next = hasNext
                        ? "\"next\":\"http://127.0.0.1/api/telemetry/data/?page=" +
                          (page + 1) + "\""
                        : "\"next\":null";
                    return JsonResponse(
                        "{\"count\":" + total + "," + next +
                        ",\"results\":[" + string.Join(",", rows) + "]}");
                },
                CancellationToken.None);

            try
            {
                var client = new DeveloperPlatformClient(baseUrl);
                client.SetCredentials("fresh-token", string.Empty);
                var cache = new TelemetryHistoryCache(cacheRoot);

                TelemetryHistorySnapshot initial = cache.SyncAsync(
                        client,
                        "7ee6a502",
                        null)
                    .GetAwaiter()
                    .GetResult();
                Check(initial.Entries.Count == 250 &&
                      initial.Manifest.TotalCount == 250 &&
                      initial.Manifest.ChainDepth == 1 &&
                      initial.Entries[0].Id == "249" &&
                      initial.Entries[249].Id == "0",
                    "full cache sync should store every page and sort by time descending");
                TelemetryHistoryCacheEntry oldEntry = initial.Entries[0];
                string oldContent = cache.LoadPageContent(
                    "7ee6a502",
                    oldEntry.SnapshotId,
                    oldEntry.Page,
                    oldEntry.PageFile,
                    oldEntry.Id);
                Check(oldContent.Contains("dev-249", StringComparison.Ordinal),
                    "cached records should lazily load full content from their page blob");

                hasNewRecords = true;
                requestCount = 0;
                TelemetryHistorySnapshot incremental = cache.UpdateLatestAsync(
                        client,
                        "7ee6a502",
                        null)
                    .GetAwaiter()
                    .GetResult();
                Check(requestCount == 1 &&
                      incremental.Entries.Count == 252 &&
                      incremental.Manifest.ChainDepth == 2 &&
                      incremental.Entries[0].Id == "1001" &&
                      incremental.Entries[1].Id == "1000" &&
                      incremental.Entries[2].Id == "249",
                    "incremental sync should stop at the first duplicate and prepend new records");
                TelemetryHistoryCacheEntry newEntry = incremental.Entries[0];
                Check(cache.LoadPageContent(
                          "7ee6a502",
                          newEntry.SnapshotId,
                          newEntry.Page,
                          newEntry.PageFile,
                          newEntry.Id)
                      .Contains("dev-1001", StringComparison.Ordinal),
                    "delta pages should load content from the new snapshot");
                Check(cache.LoadPageContent(
                          "7ee6a502",
                          oldEntry.SnapshotId,
                          oldEntry.Page,
                          oldEntry.PageFile,
                          oldEntry.Id)
                      .Contains("dev-249", StringComparison.Ordinal),
                    "incremental snapshots should keep older base page blobs readable");

                requestCount = 0;
                TelemetryHistorySnapshot unchanged = cache.UpdateLatestAsync(
                        client,
                        "7ee6a502",
                        null)
                    .GetAwaiter()
                    .GetResult();
                Check(requestCount == 1 &&
                      unchanged.Entries.Count == 252 &&
                      unchanged.Manifest.ChainDepth == 2,
                    "a duplicate on page one should prove there are no newer records");

                TelemetryHistorySnapshot loaded = cache.LoadLatestAsync("7ee6a502")
                    .GetAwaiter()
                    .GetResult();
                Check(loaded != null &&
                      loaded.Entries.Count == 252 &&
                      loaded.Entries[0].Id == "1001",
                    "latest cache manifest should reload the merged incremental snapshot");
            }
            finally
            {
                if (Directory.Exists(cacheRoot))
                    Directory.Delete(cacheRoot, recursive: true);
            }
        }

        private static int ReadQueryInt(string target, string name, int fallback)
        {
            string token = name + "=";
            int start = target.IndexOf(token, StringComparison.Ordinal);
            if (start < 0)
                return fallback;
            start += token.Length;
            int end = target.IndexOf('&', start);
            string text = end >= 0
                ? target.Substring(start, end - start)
                : target.Substring(start);
            return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
                ? value
                : fallback;
        }

        private static void TestBuiltInGitHubClientId()
        {
            Check(GitHubAuthService.DefaultClientId == "Ov23liAAniIzxPvnVxeu",
                "built-in GitHub OAuth App client id should match the organization app");
            var settings = new ReleaseManagerSettings { OAuthClientId = string.Empty };
            ReleaseManagerSettingsStore.Normalize(settings);
            Check(settings.OAuthClientId == GitHubAuthService.DefaultClientId,
                "empty GitHub client id should fall back to the built-in public client id");
        }

        private static void TestDemoDeveloperData()
        {
            DemoDataState state = DemoData.Create();
            Check(state.Announcements.Count >= 2, "demo should include announcements");
            Check(state.TelemetryStats.TotalCount > 0 &&
                  state.TelemetryStats.VersionDistribution.Count > 0 &&
                  state.TelemetryStats.VersionDistribution.All(item =>
                      item.HasUniqueDeviceData && item.UniqueDeviceCount > 0) &&
                  state.TelemetryStats.ChannelDistribution.Count == 3 &&
                  state.TelemetryStats.OsDistribution.All(item =>
                      item.HasUniqueDeviceData && item.UniqueDeviceCount > 0),
                "demo should include telemetry stats");
            Check(state.TelemetryStats.ChannelDistribution.Sum(item =>
                      item.UniqueDeviceCount) ==
                  state.TelemetryStats.UniqueDevices &&
                  state.TelemetryStats.ChannelSwitcherCount == 37 &&
                  state.TelemetryStats.ChannelTransitions.Sum(item =>
                      (int)item.NumericValue) ==
                  state.TelemetryStats.ChannelSwitcherCount,
                "demo channel headcounts should partition users and switchers should have transitions");
            Check(state.TelemetryIssues.Count > 0 && state.RecentTelemetry.Count > 0,
                "demo should include issue clusters and recent telemetry");
            Check(state.TelemetryIssues.All(issue =>
                      !string.IsNullOrWhiteSpace(issue.SampleContent) &&
                      !string.IsNullOrWhiteSpace(issue.Fingerprint)) &&
                  state.RecentTelemetry.All(row =>
                      !string.IsNullOrWhiteSpace(row.OperatingSystem)),
                "demo data should include issue details and Windows versions");
            var issueViewModel = new TelemetryIssueRowViewModel(state.TelemetryIssues[0]);
            Check(!issueViewModel.Title.StartsWith("{", StringComparison.Ordinal) &&
                  issueViewModel.FullDetailsText.Contains('\n') &&
                  !issueViewModel.FullDetailsText.Contains("\\r\\n", StringComparison.Ordinal),
                "crash issue rows should have a readable title and decoded full detail text");
        }

        private static void TestTelemetryVersionNormalization()
        {
            string[] releaseTags =
            {
                "1.8.1.13-preview1",
                "1.8.1.12",
                "1.8.1.12-net6",
                "1.8.1.11",
                "1.8.1.10-preview2",
                "1.8.1.10-preview3",
                "1.8.1.10-preview4",
                "1.8.1.10-preview4-net10",
                "1.8.1.14-beta1",
                "1.8.1.15",
                "1.8.1.15-preview1"
            };

            TelemetryVersionMapping preview = TelemetryVersionNormalizer.Normalize(
                "1.8.1.13",
                releaseTags);
            Check(preview.DisplayVersion == "1.8.1.13-preview1" &&
                  preview.WasNormalized &&
                  preview.Channel == "preview",
                "unambiguous numeric telemetry version should map to the preview release tag");

            TelemetryVersionMapping beta = TelemetryVersionNormalizer.Normalize(
                "1.8.1.14",
                releaseTags);
            Check(beta.DisplayVersion == "1.8.1.14-beta1" &&
                  beta.WasNormalized &&
                  beta.Channel == "beta",
                "numeric telemetry version should inherit the beta release channel");

            TelemetryVersionMapping unchanged = TelemetryVersionNormalizer.Normalize(
                "1.8.1.9",
                releaseTags);
            Check(unchanged.DisplayVersion == "1.8.1.9" &&
                  !unchanged.WasNormalized &&
                  !unchanged.IsAmbiguous &&
                  unchanged.Channel == "stable",
                "version without release metadata should stay unchanged");

            TelemetryVersionMapping ambiguous = TelemetryVersionNormalizer.Normalize(
                "1.8.1.10",
                releaseTags);
            Check(ambiguous.IsAmbiguous &&
                  !ambiguous.WasNormalized &&
                  ambiguous.Channel == "preview",
                "multiple prerelease tags for one numeric base must be marked ambiguous");

            TelemetryVersionMapping mixedAmbiguous = TelemetryVersionNormalizer.Normalize(
                "1.8.1.15",
                releaseTags);
            Check(mixedAmbiguous.IsAmbiguous && mixedAmbiguous.Channel == "unknown",
                "ambiguous versions spanning stable and prerelease channels must stay unknown");

            TelemetryVersionMapping alreadySuffixed = TelemetryVersionNormalizer.Normalize(
                "1.8.1.13-preview1",
                releaseTags);
            Check(alreadySuffixed.DisplayVersion == "1.8.1.13-preview1" &&
                  !alreadySuffixed.WasNormalized &&
                  alreadySuffixed.Channel == "preview",
                "telemetry version with prerelease suffix should not be rewritten");

            var comparer = Comparer<string>.Create(TelemetryVersionNormalizer.CompareVersions);
            string[] sorted = new[]
            {
                "1.8.1.9",
                "1.8.1.12",
                "1.8.1.13-preview1",
                "1.8.1.10（历史合并）"
            }.OrderByDescending(value => value, comparer).ToArray();
            Check(sorted.SequenceEqual(new[]
                {
                    "1.8.1.13-preview1",
                    "1.8.1.12",
                    "1.8.1.10（历史合并）",
                    "1.8.1.9"
                }),
                "telemetry versions must sort semantically instead of lexicographically");
        }

        private static LoopbackHttpResponse JsonResponse(string json)
        {
            return new LoopbackHttpResponse
            {
                StatusCode = 200,
                ReasonPhrase = "OK",
                ContentType = "application/json; charset=utf-8",
                Body = json
            };
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }

        private static string FindRepositoryRoot()
        {
            string directory = AppContext.BaseDirectory;
            while (!string.IsNullOrWhiteSpace(directory))
            {
                if (Directory.Exists(Path.Combine(directory, "tools", "InkCanvas.ReleaseManager")))
                    return directory;
                directory = Directory.GetParent(directory)?.FullName;
            }
            throw new DirectoryNotFoundException("Repository root not found.");
        }

        private static void Run(string name, Action test)
        {
            try
            {
                test();
                Console.WriteLine("PASS " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("FAIL " + name + ": " + ex.Message);
            }
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
            _passed++;
        }
    }
}
