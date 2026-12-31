using System;
using System.Collections.Generic;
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
            Run("telemetry version normalization and sorting", TestTelemetryVersionNormalization);
            Run("demo developer platform data", TestDemoDeveloperData);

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
                TestCurrentVersion = "1.8.1.8"
            };
            Check(editor.IsValid, "preview policy should validate");
            Check(editor.SimulationTargetText == "1.8.1.10-preview4",
                "1.8.1.8 should route to the first migration step");
            Check(editor.SimulationTone == "info",
                "optional update should use informational tone");

            editor.TestCurrentVersion = "1.8.1.10-preview4";
            Check(editor.SimulationTargetText == "1.8.1.13-preview1",
                "second range should route to the latest preview");

            editor.TestCurrentVersion = "1.8.1.13-preview1";
            Check(editor.SimulationTargetText == "—" && editor.SimulationTone == "success",
                "latest version should report up to date");

            editor.TestCurrentVersion = "1.8.1.8";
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
                            "\"os_distribution\":[{\"os\":\"Windows 11\",\"count\":40},{\"os\":\"Windows 10\",\"count\":16}]}");
                    }
                    if (target.StartsWith("/api/telemetry/issues/", StringComparison.Ordinal))
                    {
                        return JsonResponse(
                            "{\"results\":[{\"id\":\"issue-1\",\"title\":\"Crash in camera handoff\",\"priority\":\"high\",\"status\":\"open\",\"count\":7,\"affected_users_count\":3,\"last_seen\":\"2026-12-31T00:00:00Z\"}]}");
                    }
                    if (target.StartsWith("/api/telemetry/data/", StringComparison.Ordinal))
                    {
                        return JsonResponse(
                            "{\"results\":[{\"id\":\"row-1\",\"data_type\":\"trace\",\"version\":\"1.8.1.12\",\"environment\":\"prod\",\"device_id\":\"dev-a\",\"timestamp\":\"2026-12-31T00:10:00Z\",\"content\":{\"ok\":true}}]}");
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
            DeveloperTelemetryStats stats = client.GetTelemetryStatsAsync("7ee6a502")
                .GetAwaiter()
                .GetResult();
            Check(statsAttempts == 2, "401 should trigger one refresh and one retry");
            Check(refreshBody != null && refreshBody.Contains("refresh-token-1", StringComparison.Ordinal),
                "refresh request should carry the stored refresh token");
            Check(client.AccessToken == "fresh-token" && client.RefreshToken == "rotated-token",
                "rotated tokens should be retained");
            Check(stats.TotalCount == 1234 && stats.UniqueDevices == 56,
                "telemetry totals should parse");
            Check(stats.VersionDistribution.Count == 2 &&
                  stats.VersionDistribution[0].Label == "1.8.1.12" &&
                  Math.Abs(stats.VersionDistribution[0].SharePercent - 53.571) < 0.05,
                "version distribution should compute shares");

            List<DeveloperTelemetryIssue> issues = client.GetTelemetryIssuesAsync("7ee6a502")
                .GetAwaiter()
                .GetResult();
            Check(issues.Count == 1 && issues[0].Count == 7 && issues[0].AffectedUsersCount == 3,
                "telemetry issues should parse");

            List<DeveloperTelemetryDataRow> rows = client.GetRecentTelemetryAsync("7ee6a502")
                .GetAwaiter()
                .GetResult();
            Check(rows.Count == 1 && rows[0].DataType == "trace" &&
                  rows[0].ContentPreview.Contains("\"ok\":true", StringComparison.Ordinal),
                "recent telemetry rows should parse");

            List<DeveloperAnnouncement> announcements =
                client.GetPublishedAnnouncementsAsync("announcement-token")
                    .GetAwaiter()
                    .GetResult();
            Check(announcements.Count == 1 &&
                  !string.IsNullOrWhiteSpace(announcements[0].Title) &&
                  announcements[0].AnnouncementType == "update",
                "public announcements should parse localized content");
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
                  state.TelemetryStats.VersionDistribution.Count > 0,
                "demo should include telemetry stats");
            Check(state.TelemetryIssues.Count > 0 && state.RecentTelemetry.Count > 0,
                "demo should include issue clusters and recent telemetry");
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
                "1.8.1.10-preview4-net10"
            };

            TelemetryVersionMapping preview = TelemetryVersionNormalizer.Normalize(
                "1.8.1.13",
                releaseTags);
            Check(preview.DisplayVersion == "1.8.1.13-preview1" && preview.WasNormalized,
                "unambiguous numeric telemetry version should map to the preview release tag");

            TelemetryVersionMapping unchanged = TelemetryVersionNormalizer.Normalize(
                "1.8.1.9",
                releaseTags);
            Check(unchanged.DisplayVersion == "1.8.1.9" &&
                  !unchanged.WasNormalized &&
                  !unchanged.IsAmbiguous,
                "version without release metadata should stay unchanged");

            TelemetryVersionMapping ambiguous = TelemetryVersionNormalizer.Normalize(
                "1.8.1.10",
                releaseTags);
            Check(ambiguous.IsAmbiguous && !ambiguous.WasNormalized,
                "multiple prerelease tags for one numeric base must be marked ambiguous");

            TelemetryVersionMapping alreadySuffixed = TelemetryVersionNormalizer.Normalize(
                "1.8.1.13-preview1",
                releaseTags);
            Check(alreadySuffixed.DisplayVersion == "1.8.1.13-preview1" &&
                  !alreadySuffixed.WasNormalized,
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
