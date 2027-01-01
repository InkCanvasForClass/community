using System;
using System.Collections.Generic;
using Ink_Canvas.Helpers;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Services
{
    internal sealed class DemoDataState
    {
        public List<GitHubRelease> Releases { get; set; } = new List<GitHubRelease>();
        public List<GitHubWorkflowRun> WorkflowRuns { get; set; } = new List<GitHubWorkflowRun>();
        public List<PolicyFileSnapshot> PolicySnapshots { get; set; } = new List<PolicyFileSnapshot>();
        public List<DeveloperAnnouncement> Announcements { get; set; } =
            new List<DeveloperAnnouncement>();
        public DeveloperTelemetryStats TelemetryStats { get; set; } =
            new DeveloperTelemetryStats();
        public List<DeveloperTelemetryIssue> TelemetryIssues { get; set; } =
            new List<DeveloperTelemetryIssue>();
        public List<DeveloperTelemetryDataRow> RecentTelemetry { get; set; } =
            new List<DeveloperTelemetryDataRow>();
    }

    internal static class DemoData
    {
        private const string PreviewManifestSha =
            "b6b0037bac65d3b2dba0caa031cddcff72bc4ad099f9b85869f878f35feadc0d";
        private const string Preview4ManifestSha =
            "eb8db04a617473856423936bb644e60e9ba3b9bfcf9b22ec013353ba33f08452";
        private const string StableManifestSha =
            "d467877c8c160d524641384468b3b3ac223205feb16d64b55c0e346bc38a80af";

        internal static DemoDataState Create()
        {
            var state = new DemoDataState();
            state.Releases.Add(CreateRelease(
                504061117,
                "1.8.1.13-preview1",
                "ICC CE 1.8.1.13-preview1 (.NET 10)",
                false,
                true,
                "<!-- icc-update-channel: preview -->\n<!-- icc-release-scope: net10-only -->",
                new DateTimeOffset(2026, 12, 30, 14, 38, 7, TimeSpan.Zero),
                "net10",
                PreviewManifestSha));
            state.Releases.Add(CreateRelease(
                502019262,
                "1.8.1.12",
                "ICC CE 1.8.1.12 (.NET 6)",
                false,
                false,
                "<!-- icc-update-channel: stable -->\n<!-- icc-release-scope: net6-only -->",
                new DateTimeOffset(2026, 12, 29, 7, 43, 39, TimeSpan.Zero),
                "net6",
                StableManifestSha));
            state.Releases.Add(CreateRelease(
                502021091,
                "1.8.1.12-net6",
                "ICC CE 1.8.1.12 (.NET 6 legacy alias)",
                false,
                true,
                "<!-- icc-update-channel: stable -->",
                new DateTimeOffset(2026, 12, 29, 7, 43, 43, TimeSpan.Zero),
                "net6",
                StableManifestSha));
            state.Releases.Add(CreateRelease(
                506000001,
                "1.8.1.14",
                "ICC CE 1.8.1.14",
                true,
                false,
                "<!-- icc-update-channel: stable -->\n<!-- icc-release-scope: both -->\n\nRelease assets are staged while waiting for the required runtime artifacts.",
                new DateTimeOffset(2026, 12, 31, 8, 0, 0, TimeSpan.Zero),
                "net6",
                StableManifestSha));

            state.WorkflowRuns.Add(new GitHubWorkflowRun
            {
                Id = 52471200313,
                RunNumber = 218,
                DisplayTitle = "Pre-release and Changelog",
                Event = "workflow_dispatch",
                HeadBranch = "net10",
                HeadSha = "48d1fa0abc1234",
                Status = "completed",
                Conclusion = "success",
                CreatedAt = new DateTimeOffset(2026, 12, 29, 7, 15, 33, TimeSpan.Zero),
                UpdatedAt = new DateTimeOffset(2026, 12, 29, 7, 46, 12, TimeSpan.Zero),
                HtmlUrl = "https://github.com/InkCanvasForClass/community/actions"
            });
            state.WorkflowRuns.Add(new GitHubWorkflowRun
            {
                Id = 52480000101,
                RunNumber = 219,
                DisplayTitle = "Pre-release and Changelog",
                Event = "push",
                HeadBranch = "net10",
                HeadSha = "42cc0df3def5678",
                Status = "in_progress",
                Conclusion = null,
                CreatedAt = new DateTimeOffset(2026, 12, 31, 8, 5, 0, TimeSpan.Zero),
                UpdatedAt = new DateTimeOffset(2026, 12, 31, 8, 8, 0, TimeSpan.Zero),
                HtmlUrl = "https://github.com/InkCanvasForClass/community/actions"
            });
            state.WorkflowRuns.Add(new GitHubWorkflowRun
            {
                Id = 51952905099,
                RunNumber = 217,
                DisplayTitle = "Pre-release and Changelog",
                Event = "workflow_dispatch",
                HeadBranch = "net6",
                HeadSha = "4f9aec88abc9012",
                Status = "completed",
                Conclusion = "cancelled",
                CreatedAt = new DateTimeOffset(2026, 12, 26, 13, 14, 52, TimeSpan.Zero),
                UpdatedAt = new DateTimeOffset(2026, 12, 26, 13, 22, 0, TimeSpan.Zero),
                HtmlUrl = "https://github.com/InkCanvasForClass/community/actions"
            });

            state.PolicySnapshots.Add(CreatePolicy(
                "stable/net6.json",
                "stable",
                "net6",
                2026122806,
                "1.8.1.12",
                new[]
                {
                    new UpdatePolicyStep
                    {
                        Id = "release-1.8.1.12",
                        From = new UpdatePolicyVersionRange
                        {
                            MinInclusive = "1.8.1.8",
                            MaxExclusive = "1.8.1.12"
                        },
                        Target = "1.8.1.12",
                        Severity = "optional",
                        TargetRuntime = "net6",
                        Reason = "Published stable release 1.8.1.12"
                    }
                },
                new Dictionary<string, UpdatePolicyPackage>
                {
                    ["1.8.1.12"] = new UpdatePolicyPackage
                    {
                        ReleaseTag = "1.8.1.12-net6",
                        Manifest = "InkCanvasForClass.CE.1.8.1.12.manifest.json",
                        ManifestSha256 = StableManifestSha
                    }
                }));
            state.PolicySnapshots.Add(CreatePolicy(
                "stable/net10.json",
                "stable",
                "net10",
                2026122802,
                "1.8.1.9",
                Array.Empty<UpdatePolicyStep>(),
                new Dictionary<string, UpdatePolicyPackage>()));
            state.PolicySnapshots.Add(CreatePolicy(
                "beta/net10.json",
                "beta",
                "net10",
                2026122802,
                "1.8.1.9",
                Array.Empty<UpdatePolicyStep>(),
                new Dictionary<string, UpdatePolicyPackage>()));
            state.PolicySnapshots.Add(CreatePolicy(
                "preview/net10.json",
                "preview",
                "net10",
                2026122809,
                "1.8.1.13-preview1",
                new[]
                {
                    new UpdatePolicyStep
                    {
                        Id = "release-1.8.1.10-preview4",
                        From = new UpdatePolicyVersionRange
                        {
                            MinInclusive = "1.8.1.8",
                            MaxExclusive = "1.8.1.10-preview4"
                        },
                        Target = "1.8.1.10-preview4",
                        Severity = "optional",
                        TargetRuntime = "net10",
                        Reason = "Published preview release 1.8.1.10-preview4"
                    },
                    new UpdatePolicyStep
                    {
                        Id = "release-1.8.1.13-preview1",
                        From = new UpdatePolicyVersionRange
                        {
                            MinInclusive = "1.8.1.10-preview4",
                            MaxExclusive = "1.8.1.13-preview1"
                        },
                        Target = "1.8.1.13-preview1",
                        Severity = "optional",
                        TargetRuntime = "net10",
                        Reason = "Published preview release 1.8.1.13-preview1"
                    }
                },
                new Dictionary<string, UpdatePolicyPackage>
                {
                    ["1.8.1.10-preview4"] = new UpdatePolicyPackage
                    {
                        ReleaseTag = "1.8.1.10-preview4-net10",
                        Manifest = "InkCanvasForClass.CE.1.8.1.10-preview4.manifest.json",
                        ManifestSha256 = Preview4ManifestSha
                    },
                    ["1.8.1.13-preview1"] = new UpdatePolicyPackage
                    {
                        ReleaseTag = "1.8.1.13-preview1",
                        Manifest = "InkCanvasForClass.CE.1.8.1.13-preview1.manifest.json",
                        ManifestSha256 = PreviewManifestSha
                    }
                }));
            state.PolicySnapshots.Add(CreateInactivePolicy("beta/net6.json", "beta", "net6"));
            state.PolicySnapshots.Add(CreateInactivePolicy("preview/net6.json", "preview", "net6"));

            state.Announcements.Add(new DeveloperAnnouncement
            {
                Id = "b793f59b",
                Software = "7ee6a502",
                SoftwareName = "ICC-CE",
                AnnouncementType = "update",
                Level = "normal",
                Title = "1.8.1.13-preview1 已发布",
                Content = "### 1.8.1.13-preview1（.NET 10）已发布\n\n预览版用户请保持“预览版”通道并重新检查更新。该版本修复了历史版本回滚，之后可在历史版本中选择 `1.8.1.9` 返回稳定版。\n\n> 预览版可能不稳定，主力教学设备建议继续使用正式版。",
                ActionUrl = "https://github.com/InkCanvasForClass/community/release",
                Status = "published",
                Priority = 20,
                PublishedAt = new DateTimeOffset(2026, 12, 29, 19, 23, 49, TimeSpan.FromHours(8))
            });
            state.Announcements.Add(new DeveloperAnnouncement
            {
                Id = "7502b380",
                Software = "7ee6a502",
                SoftwareName = "ICC-CE",
                AnnouncementType = "urgent",
                Level = "critical",
                Title = "1.8.1.4 误更新为 .NET 6 版本处理提示",
                Content = "如果从 1.8.1.2 更新到 1.8.1.4 后变成了 .NET 6 版本，请切换运行时到 .NET 10，并在历史版本中选择 `1.8.1.9` 回滚。",
                Status = "published",
                Priority = 30,
                PublishedAt = new DateTimeOffset(2026, 12, 29, 19, 16, 27, TimeSpan.FromHours(8))
            });
            state.TelemetryStats = new DeveloperTelemetryStats
            {
                TotalCount = 128_430,
                UniqueDevices = 3_271,
                VersionDistribution = new List<TelemetryDistributionItem>
                {
                    new TelemetryDistributionItem { Label = "1.8.1.13-preview1", ValueText = "4,280", NumericValue = 4280, UniqueDeviceCount = 1180, HasUniqueDeviceData = true, SharePercent = 42 },
                    new TelemetryDistributionItem { Label = "1.8.1.12", ValueText = "3,104", NumericValue = 3104, UniqueDeviceCount = 960, HasUniqueDeviceData = true, SharePercent = 30 },
                    new TelemetryDistributionItem { Label = "1.8.1.11", ValueText = "1,892", NumericValue = 1892, UniqueDeviceCount = 640, HasUniqueDeviceData = true, SharePercent = 18 },
                    new TelemetryDistributionItem { Label = "1.8.1.9", ValueText = "1,021", NumericValue = 1021, UniqueDeviceCount = 420, HasUniqueDeviceData = true, SharePercent = 10 }
                },
                ChannelDistribution = new List<TelemetryDistributionItem>
                {
                    new TelemetryDistributionItem { Label = "Release", Channel = "stable", ValueText = "833", NumericValue = 833, UniqueDeviceCount = 1421, HasUniqueDeviceData = true, SharePercent = 43 },
                    new TelemetryDistributionItem { Label = "Beta", Channel = "beta", ValueText = "478", NumericValue = 478, UniqueDeviceCount = 950, HasUniqueDeviceData = true, SharePercent = 29 },
                    new TelemetryDistributionItem { Label = "Preview", Channel = "preview", ValueText = "136", NumericValue = 136, UniqueDeviceCount = 900, HasUniqueDeviceData = true, SharePercent = 28 }
                },
                ChannelSwitcherCount = 37,
                ChannelTransitions = new List<TelemetryDistributionItem>
                {
                    new TelemetryDistributionItem { Label = "stable>beta", NumericValue = 14, ValueText = "14" },
                    new TelemetryDistributionItem { Label = "stable>preview", NumericValue = 9, ValueText = "9" },
                    new TelemetryDistributionItem { Label = "beta>preview", NumericValue = 7, ValueText = "7" },
                    new TelemetryDistributionItem { Label = "preview>stable", NumericValue = 4, ValueText = "4" },
                    new TelemetryDistributionItem { Label = "beta>stable", NumericValue = 3, ValueText = "3" }
                },
                EnvironmentDistribution = new List<TelemetryDistributionItem>
                {
                    new TelemetryDistributionItem { Label = "prod", ValueText = "10,012", NumericValue = 10012, SharePercent = 96 },
                    new TelemetryDistributionItem { Label = "dev", ValueText = "285", NumericValue = 285, SharePercent = 4 }
                },
                OsDistribution = new List<TelemetryDistributionItem>
                {
                    new TelemetryDistributionItem { Label = "Windows 11", ValueText = "7,842", NumericValue = 7842, UniqueDeviceCount = 2180, HasUniqueDeviceData = true, SharePercent = 68 },
                    new TelemetryDistributionItem { Label = "Windows 10", ValueText = "3,671", NumericValue = 3671, UniqueDeviceCount = 1420, HasUniqueDeviceData = true, SharePercent = 32 }
                }
            };
            state.TelemetryIssues.Add(new DeveloperTelemetryIssue
            {
                Id = "telem-1042",
                Title = "Vmr9Allocator: device removed during booth camera handoff",
                Fingerprint = "6f4c5b893e1bc70d842c20d1ffc9ad11",
                Priority = "high",
                Status = "open",
                Count = 27,
                AffectedUsersCount = 11,
                LastSeen = new DateTimeOffset(2026, 12, 31, 7, 42, 0, TimeSpan.FromHours(8)),
                SampleContent = "{\"has_crash_log\":true,\"has_runtime_log\":true,\"crash_file\":{\"file_type\":\"崩溃日志\",\"file_name\":\"Crash_2026-12-31-07-42-00.txt\",\"content\":\"[2026-12-31 07:41:58] UI线程未处理异常: Vmr9Allocator device removed\\r\\n[2026-12-31 07:42:00] 正在保存崩溃日志与运行状态\"}}"
            });
            state.TelemetryIssues.Add(new DeveloperTelemetryIssue
            {
                Id = "telem-1038",
                Title = "Manifest range probe timeout on fallback source",
                Fingerprint = "21e91f1d7e7469fb509cf782a6909240",
                Priority = "normal",
                Status = "resolving",
                Count = 14,
                AffectedUsersCount = 8,
                LastSeen = new DateTimeOffset(2026, 12, 30, 22, 18, 0, TimeSpan.FromHours(8)),
                SampleContent = "{\"error\":\"Manifest range probe timeout\",\"source\":\"fallback\",\"timeout_ms\":8000,\"retry_count\":2}"
            });
            state.RecentTelemetry.Add(new DeveloperTelemetryDataRow
            {
                Id = "row-1",
                DataType = "trace",
                Version = "1.8.1.13-preview1",
                Environment = "prod",
                DeviceId = "device-7fd2…",
                OperatingSystem = "Windows 11",
                Timestamp = new DateTimeOffset(2026, 12, 31, 7, 55, 12, TimeSpan.FromHours(8)),
                Content = "{\"telemetry_level\":\"Basic\",\"update_channel\":\"Preview\",\"os\":\"Windows 11\",\"working_set_mb\":386,\"processor_count\":6,\"usage_stats\":{\"launch_count\":732,\"weekly_launch_count\":13,\"total_usage_seconds\":5568194,\"average_session_seconds\":7606.8},\"update_priority\":\"High\",\"usage_frequency\":\"High\"}",
                ContentPreview = "{\"telemetry_level\":\"Basic\",\"update_channel\":\"Preview\",\"usage_stats\":{…}}"
            });
            state.RecentTelemetry.Add(new DeveloperTelemetryDataRow
            {
                Id = "row-2",
                DataType = "log",
                Version = "1.8.1.12",
                Environment = "prod",
                DeviceId = "device-22ab…",
                OperatingSystem = "Windows 10",
                Timestamp = new DateTimeOffset(2026, 12, 31, 7, 41, 3, TimeSpan.FromHours(8)),
                Content = "{\"has_crash_log\":true,\"crash_file\":{\"file_name\":\"Crash_2026-12-31.txt\"}}",
                ContentPreview = "{\"has_crash_log\":true,\"crash_file\":{\"file_name\":\"Crash_2026-12-31.txt\"}}"
            });
            return state;
        }

        private static GitHubRelease CreateRelease(
            long id,
            string tag,
            string name,
            bool draft,
            bool prerelease,
            string body,
            DateTimeOffset publishedAt,
            string runtime,
            string manifestSha)
        {
            string version = ReleaseVersionHelper.DeriveVersionFromReleaseTag(tag);
            var release = new GitHubRelease
            {
                Id = id,
                TagName = tag,
                Name = name,
                Draft = draft,
                Prerelease = prerelease,
                Body = body,
                CreatedAt = publishedAt.AddMinutes(-20),
                PublishedAt = draft ? (DateTimeOffset?)null : publishedAt,
                HtmlUrl = "https://github.com/InkCanvasForClass/community-release/releases/tag/" + tag,
                Assets = new List<GitHubReleaseAsset>()
            };
            string suffix = runtime == "net10" ? "-net10" : string.Empty;
            foreach (string architecture in new[] { "x64", "x86", "arm64" })
            {
                release.Assets.Add(new GitHubReleaseAsset
                {
                    Id = id + release.Assets.Count + 1,
                    Name = $"InkCanvasForClass.CE.{version}-{architecture}{suffix}.zip",
                    Size = 48_000_000 + release.Assets.Count * 1_300_000,
                    DownloadCount = 20 + release.Assets.Count * 7,
                    BrowserDownloadUrl = "https://github.com/InkCanvasForClass/community-release/releases"
                });
                release.Assets.Add(new GitHubReleaseAsset
                {
                    Id = id + release.Assets.Count + 1,
                    Name = $"InkCanvasForClass.CE.{version}-{architecture}{suffix}.Setup.exe",
                    Size = 52_000_000 + release.Assets.Count * 1_100_000,
                    DownloadCount = 14 + release.Assets.Count * 5,
                    BrowserDownloadUrl = "https://github.com/InkCanvasForClass/community-release/releases"
                });
            }
            release.Assets.Add(new GitHubReleaseAsset
            {
                Id = id + 99,
                Name = $"InkCanvasForClass.CE.{version}.manifest.json",
                Size = 84_000,
                DownloadCount = 0,
                Digest = "sha256:" + manifestSha,
                BrowserDownloadUrl = "https://github.com/InkCanvasForClass/community-release/releases"
            });
            return release;
        }

        private static PolicyFileSnapshot CreatePolicy(
            string path,
            string channel,
            string track,
            long revision,
            string latest,
            IReadOnlyList<UpdatePolicyStep> steps,
            Dictionary<string, UpdatePolicyPackage> packages)
        {
            var issuedAt = new DateTimeOffset(2026, 12, 28, 0, 0, 0, TimeSpan.Zero);
            var document = new UpdatePolicyDocument
            {
                SchemaVersion = 1,
                Channel = channel,
                Track = track,
                Revision = revision,
                IssuedAt = issuedAt,
                ExpiresAt = issuedAt.AddDays(180),
                Latest = latest,
                RolloutPercent = 100,
                MinimumUpdaterVersion = "1.8.1.8",
                Steps = new List<UpdatePolicyStep>(steps),
                RevokedVersions = new List<string>(),
                Packages = packages,
                DeviceOverrides = new Dictionary<string, UpdatePolicyDeviceOverride>(
                    StringComparer.OrdinalIgnoreCase)
            };
            return new PolicyFileSnapshot
            {
                Descriptor = FindDescriptor(path),
                Sha = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"),
                Json = PolicyJson.Serialize(document),
                LoadedAt = DateTimeOffset.Now
            };
        }

        private static PolicyFileSnapshot CreateInactivePolicy(
            string path,
            string channel,
            string track)
        {
            return CreatePolicy(
                path,
                channel,
                track,
                2026122802,
                "1.8.1.9",
                Array.Empty<UpdatePolicyStep>(),
                new Dictionary<string, UpdatePolicyPackage>());
        }

        private static PolicyFileDescriptor FindDescriptor(string path)
        {
            foreach (PolicyFileDescriptor descriptor in PolicyFileDescriptor.KnownFiles)
            {
                if (string.Equals(descriptor.Path, path, StringComparison.OrdinalIgnoreCase))
                    return descriptor;
            }
            throw new InvalidOperationException("Unknown descriptor: " + path);
        }
    }
}
