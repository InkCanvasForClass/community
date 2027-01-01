using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json.Linq;

namespace InkCanvas.Calibration.Tests
{
    internal static class AutoUpdateSelectionTests
    {
        public static void RunAll()
        {
            var previousSettings = SettingsManager.Settings;
            try
            {
                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                IncrementalSourcesAndDeadMirrorsAreConfiguredCorrectly();
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("v1.8.1.5"), "net10 x64 framework-dependent file name");
                AssertEqual(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip?download=1",
                    AutoUpdateHelper.AppendUpdatePackageSuffixBeforeZipExtension(
                        "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip?download=1"),
                    "net10 x64 mirror URL");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual(false, AutoUpdateHelper.IsSelfContainedUpdatePackageSelected(),
                    "net10 must ignore the legacy self-contained update option");
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x64 normalizes to framework-dependent package");
                AssertEqual(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.AppendUpdatePackageSuffixBeforeZipExtension(
                        "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip"),
                    "net10 mirror URL ignores the legacy self-contained option");
                var net10CnbCandidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates("1.8.1.6", new[]
                {
                    new AutoUpdateHelper.UpdateLineGroup
                    {
                        GroupName = "cnb",
                        DownloadUrlFormat = "https://cnb.cool/InkCanvasForClass/community/-/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        SupportsIncrementalDownload = true
                    }
                });
                AssertEqual(
                    "https://cnb.cool/InkCanvasForClass/community/-/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6-x64-net10.zip",
                    net10CnbCandidates[0].PackageUrl,
                    "net10 CNB incremental package ignores the legacy self-contained option");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x86 framework-dependent file name");
                AssertEqual(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.AppendUpdatePackageSuffixBeforeZipExtension(
                        "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip"),
                    "net10 x86 mirror URL");
                AssertEqual("DownloadV1.8.1.5_x86Status.txt",
                    Path.GetFileName(AutoUpdateHelper.GetUpdateDownloadStatusFilePath("1.8.1.5")),
                    "x86 download status file uses the explicit x86 token");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x86 normalizes to framework-dependent package");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.Arm64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("arm64", AutoUpdateHelper.GetUpdateArchitectureToken(), "arm64 architecture token");
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-arm64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 arm64 framework-dependent file name");
                AssertEqual(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-arm64-net10.zip",
                    AutoUpdateHelper.AppendUpdatePackageSuffixBeforeZipExtension(
                        "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip"),
                    "net10 arm64 mirror URL");
                AssertEqual("DownloadV1.8.1.5_arm64Status.txt",
                    Path.GetFileName(AutoUpdateHelper.GetUpdateDownloadStatusFilePath("1.8.1.5")),
                    "arm64 download status file must not collide with x86");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.Arm64, UpdatePackageRuntime.SelfContained);
                AssertEqual(false, AutoUpdateHelper.IsSelfContainedUpdatePackageSelected(),
                    "net10 arm64 ignores the legacy self-contained update option");
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-arm64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 arm64 normalizes to framework-dependent package");
                var net10Arm64CnbCandidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates("1.8.1.6", new[]
                {
                    new AutoUpdateHelper.UpdateLineGroup
                    {
                        GroupName = "cnb",
                        DownloadUrlFormat = "https://cnb.cool/InkCanvasForClass/community/-/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        SupportsIncrementalDownload = true
                    }
                });
                AssertEqual(
                    "https://cnb.cool/InkCanvasForClass/community/-/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6-arm64-net10.zip",
                    net10Arm64CnbCandidates[0].PackageUrl,
                    "net10 arm64 CNB incremental package");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X86, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"),
                    "net6 x86 framework-dependent package has no -x86 suffix");
                AssertEqual(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip",
                    AutoUpdateHelper.AppendUpdatePackageSuffixBeforeZipExtension(
                        "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip"),
                    "net6 x86 framework-dependent mirror URL stays unmarked");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual(true, AutoUpdateHelper.IsSelfContainedUpdatePackageSelected(),
                    "net6 update target still supports self-contained packages");
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-selfcontained.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net6 file name stays compatible");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.Arm64, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-arm64-selfcontained.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net6 arm64 self-contained file name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual(null, AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(
                    CreateRelease("1.8.1.4", "ICC CE 1.8.1.4 (.NET 6)", "1.8.1.4-x64.zip")),
                    "net10 must reject an unmarked net6 package");

                var legacyNet10Release = CreateRelease("1.8.1.2", "ICC CE 1.8.1.2 (.NET 10)", "1.8.1.2-x64.zip");
                AssertEqual(true, AutoUpdateHelper.ReleaseTitleExplicitlyTargetsNet10(legacyNet10Release),
                    "legacy release title should be recognized as .NET 10");
                AssertEqual("InkCanvasForClass.CE.1.8.1.2-x64.zip",
                    legacyNet10Release["assets"][0]["name"]?.ToString(),
                    "test release should contain the expected asset name");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.2-x64.zip",
                    legacyNet10Release["assets"][0]["browser_download_url"]?.ToString(),
                    "test release should contain the expected download URL");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.2-x64.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromAssets(
                        legacyNet10Release["assets"], "1.8.1.2", true),
                    "explicit legacy mode should select the unmarked asset");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.2-x64.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(legacyNet10Release),
                    "legacy .NET 10 unmarked assets remain compatible");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                var combined = CreateRelease("1.8.1.5", "ICC CE 1.8.1.5 (.NET 6 / .NET 10)",
                    "1.8.1.5-x64.zip", "1.8.1.5-x64-selfcontained.zip",
                    "1.8.1.5-x64-net10.zip", "1.8.1.5-arm64-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "net10 selects its framework-dependent asset in a combined release");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.Arm64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-arm64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "net10 arm64 selects its framework-dependent asset in a combined release");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-selfcontained.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "net6 selects the compatible asset in a combined release");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                var fallback = CreateRelease("1.8.1.5", "ICC CE 1.8.1.5 (.NET 10)",
                    "1.8.1.5-x64.zip", "1.8.1.5-x64-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(fallback),
                    "net10 self-contained option falls back to the framework-dependent branch package");

                AssertEqual(false, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.4-x64.zip",
                    "ICC CE 1.8.1.4 (.NET 6)", "This build targets .NET 6"),
                    "smart update for net10 must reject a .NET 6 result");
                AssertEqual(true, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    "ICC CE 1.8.1.5", null),
                    "smart update accepts a URL marked with -net10");
                AssertEqual(true, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    null, "ICC CE 1.8.1.5 (.NET 10)", null),
                    "smart update accepts explicit .NET 10 metadata before URL resolution");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual(true, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.4-x64.zip",
                    "ICC CE 1.8.1.4 (.NET 6)", null),
                    "net6 accepts an unmarked download URL");
                AssertEqual(false, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    "ICC CE 1.8.1.5 (.NET 6)", null),
                    "net6 must reject a -net10 download URL");

                AssertEqual(true, AutoUpdateHelper.IsRuntimeRepairRequiredFor(false, "net10"),
                    "net6 build with net10 selected requires automatic runtime repair");
                AssertEqual(false, AutoUpdateHelper.IsRuntimeRepairRequiredFor(false, "net6"),
                    "net6 build with net6 selected does not require repair");
                AssertEqual(false, AutoUpdateHelper.IsRuntimeRepairRequiredFor(true, "net10"),
                    "net10 build with net10 selected does not require repair");
                AssertEqual(false, AutoUpdateHelper.IsRuntimeRepairRequiredFor(true, "net6"),
                    "net10 build is not automatically downgraded");
                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.7-beta2", "1.8.1.7-beta1") > 0,
                    "beta sequence must increase within one base version");
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.7-preview3", "1.8.1.7-beta2") > 0,
                    "pre-release sequence is shared across beta and preview");
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.8-beta1", "1.8.1.7-beta9") > 0,
                    "incrementing the base version orders newer than an older base");
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.7", "1.8.1.7-preview3") > 0,
                    "a stable release ranks above pre-releases at the same base");
                AssertEqual("InkCanvasForClass.CE.1.8.1.7-beta2-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.7-beta2"),
                    "pre-release suffix must be preserved in package names");

                var releaseRepositories = AutoUpdateHelper.GetGithubReleaseHistoryRepositories(UpdateChannel.Release);
                AssertEqual(true, releaseRepositories.Contains("InkCanvasForClass/community"),
                    "history includes the legacy community repository");
                AssertEqual(true, releaseRepositories.Contains("InkCanvasForClass/community-release"),
                    "history includes the policy release repository");

                var historicalGroups = AutoUpdateHelper.BuildHistoricalDownloadGroups(
                    "https://github.com/InkCanvasForClass/community/releases/download/1.8.1.9/InkCanvasForClass.CE.1.8.1.9-x64-net10.zip");
                AssertEqual(true, historicalGroups.Count >= 3, "historical download groups include mirror fallbacks");
                AssertEqual(true, historicalGroups[0].IsDirectDownloadUrl,
                    "historical package URL is used as an exact asset URL");
                AssertEqual(
                    "https://github.com/InkCanvasForClass/community/releases/download/1.8.1.9/InkCanvasForClass.CE.1.8.1.9-x64-net10.zip",
                    historicalGroups[0].DownloadUrlFormat,
                    "historical rollback keeps the exact asset name instead of appending another suffix");
                AssertEqual(
                    "https://gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/1.8.1.9/InkCanvasForClass.CE.1.8.1.9-x64-net10.zip",
                    historicalGroups[1].DownloadUrlFormat,
                    "historical rollback keeps proxy fallback URLs intact");

                var policyReleaseGroups = AutoUpdateHelper.BuildHistoricalDownloadGroups(
                    "https://github.com/InkCanvasForClass/community-release/releases/download/1.8.1.12/InkCanvasForClass.CE.1.8.1.12-x64-net6.zip");
                AssertEqual(true, policyReleaseGroups.Any(group =>
                        group.DownloadUrlFormat == "https://cnb.cool/InkCanvasForClass/community-release/-/releases/download/1.8.1.12/InkCanvasForClass.CE.1.8.1.12-x64-net6.zip"),
                    "community-release historical URLs include CNB fallback");

                ReleaseEligibilityAndCnbFilteringTests();
                RepositoryOverrideRoutesOnlyToFork();
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void ReleaseEligibilityAndCnbFilteringTests()
        {
            Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);

            var draftRelease = CreateRelease("1.8.2.0", "ICC CE 1.8.2.0 (.NET 10)", "1.8.2.0-x64-net10.zip");
            draftRelease["draft"] = true;
            draftRelease["prerelease"] = false;
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(draftRelease, UpdateChannel.Beta),
                "draft releases must never be eligible");

            var prerelease = CreateRelease("1.8.1.7-beta1", "ICC CE 1.8.1.7-beta1 (Beta / .NET 10)", "1.8.1.7-beta1-x64-net10.zip");
            prerelease["draft"] = false;
            prerelease["prerelease"] = true;
            prerelease["body"] = "<!-- icc-update-channel: beta -->\nBeta notes";
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(prerelease, UpdateChannel.Release),
                "Release channel must exclude GitHub prereleases");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(prerelease, UpdateChannel.Preview),
                "Preview channel must reject a Beta release");
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(prerelease, UpdateChannel.Beta),
                "Beta channel accepts releases explicitly marked as beta");
            AssertEqual(UpdateChannel.Beta,
                AutoUpdateHelper.TryGetGithubReleaseChannelMarker(prerelease),
                "release body channel marker should be parsed");

            var previewRelease = CreateRelease("1.8.1.7-preview2", "ICC CE 1.8.1.7-preview2 (Preview / .NET 10)", "1.8.1.7-preview2-x64-net10.zip");
            previewRelease["draft"] = false;
            previewRelease["prerelease"] = true;
            previewRelease["body"] = "<!-- icc-update-channel: preview -->\nPreview notes";
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(previewRelease, UpdateChannel.Preview),
                "Preview channel accepts releases explicitly marked as preview");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(previewRelease, UpdateChannel.Beta),
                "Beta channel must reject a Preview release");

            var unmarkedPrerelease = CreateRelease("1.8.1.7-beta3", "ICC CE 1.8.1.7-beta3 (.NET 10)", "1.8.1.7-beta3-x64-net10.zip");
            unmarkedPrerelease["draft"] = false;
            unmarkedPrerelease["prerelease"] = true;
            unmarkedPrerelease["body"] = "";
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(unmarkedPrerelease, UpdateChannel.Preview),
                "unmarked legacy prereleases must not enter Preview");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(unmarkedPrerelease, UpdateChannel.Beta),
                "unmarked legacy prereleases must not enter Beta");

            var stableRelease = CreateRelease("1.8.1.6", "ICC CE 1.8.1.6 (.NET 10)", "1.8.1.6-x64-net10.zip");
            stableRelease["draft"] = false;
            stableRelease["prerelease"] = false;
            stableRelease["body"] = "<!-- icc-update-channel: stable -->\nStable notes";
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(stableRelease, UpdateChannel.Release),
                "stable release accepts the stable channel marker");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(stableRelease, UpdateChannel.Beta),
                "Beta must not accept a stable release marker");

            var net10OnlyWithManifest = CreateRelease(
                "1.8.2.0",
                "ICC CE 1.8.2.0 (.NET 10)",
                "1.8.2.0-x64-net10.zip",
                "1.8.2.0.manifest.json");
            net10OnlyWithManifest["draft"] = false;
            net10OnlyWithManifest["prerelease"] = false;
            Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(net10OnlyWithManifest, UpdateChannel.Release),
                "net6 client must not match a net10-only release just because a unified manifest exists");

            var net6OnlyWithManifest = CreateRelease(
                "1.8.1.12",
                "ICC CE 1.8.1.12 (.NET 6)",
                "1.8.1.12-x64-net6.zip",
                "1.8.1.12-x86-net6.zip",
                "1.8.1.12-arm64-net6.zip",
                "1.8.1.12.manifest.json");
            net6OnlyWithManifest["draft"] = false;
            net6OnlyWithManifest["prerelease"] = false;
            net6OnlyWithManifest["body"] = "<!-- icc-update-channel: stable -->\nNet6 stable";
            Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
            AssertEqual(null,
                AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(net6OnlyWithManifest),
                "net10 must not select a net6-only zip");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(
                    net6OnlyWithManifest,
                    UpdateChannel.Release),
                "net10 client must not match a net6-only release just because a unified manifest exists");

            var legacyNet6WithManifest = CreateRelease(
                "1.8.1.11",
                "ICC CE 1.8.1.11 (.NET 6)",
                "1.8.1.11-x64.zip",
                "1.8.1.11.manifest.json");
            legacyNet6WithManifest["draft"] = false;
            legacyNet6WithManifest["prerelease"] = false;
            legacyNet6WithManifest["body"] = "<!-- icc-update-channel: stable -->\nNet6 stable";
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(
                    legacyNet6WithManifest,
                    UpdateChannel.Release),
                "net10 client must not match a legacy-named net6 release with a manifest");

            var previewNet10WithManifest = CreateRelease(
                "1.8.1.13-preview1",
                "ICC CE 1.8.1.13-preview1 (Preview / .NET 10)",
                "1.8.1.13-preview1-x64-net10.zip",
                "1.8.1.13-preview1.manifest.json");
            previewNet10WithManifest["draft"] = false;
            previewNet10WithManifest["prerelease"] = true;
            previewNet10WithManifest["body"] = "<!-- icc-update-channel: preview -->\nPreview";
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(
                    previewNet10WithManifest,
                    UpdateChannel.Preview),
                "net10 preview release with manifest remains eligible");

            var customPackageNet10 = CreateRelease(
                "1.8.2.0",
                "ICC CE 1.8.2.0 (.NET 10)",
                "custom-package.zip",
                "1.8.2.0.manifest.json");
            customPackageNet10["draft"] = false;
            customPackageNet10["prerelease"] = false;
            customPackageNet10["body"] = "<!-- icc-update-channel: stable -->\nNet10 stable";
            AssertEqual(null,
                AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(customPackageNet10),
                "custom package name needs manifest mapping");
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(
                    customPackageNet10,
                    UpdateChannel.Release),
                "net10 release explicitly targeting net10 may use manifest mapping");

            string mixedCnbHtml =
                "<html>" +
                "<a>InkCanvasForClass.CE.1.8.1.0-x64-net10.zip</a>" +
                "<a>InkCanvasForClass.CE.1.8.1.5-x64-net10.zip</a>" +
                "<a>InkCanvasForClass.CE.1.8.2.0-x64.zip</a>" +
                "<a>InkCanvasForClass.CE.1.8.2.1-x64.zip</a>" +
                "</html>";
            AssertEqual("1.8.1.5",
                AutoUpdateHelper.ExtractHighestVersionFromCnbPageHtml(mixedCnbHtml, UpdateChannel.Release, "net10"),
                "CNB Release + net10 must skip net6-only assets");
            AssertEqual("1.8.1.5",
                AutoUpdateHelper.ExtractHighestVersionFromCnbPageHtml(mixedCnbHtml, UpdateChannel.Beta, "net10"),
                "CNB Beta + net10 must skip net6-only assets and pick highest net10 prerelease");
            AssertEqual("1.8.2.1",
                AutoUpdateHelper.ExtractHighestVersionFromCnbPageHtml(mixedCnbHtml, UpdateChannel.Release, "net6"),
                "CNB Release + net6 must skip net10 assets");
        }

        private static void RepositoryOverrideRoutesOnlyToFork()
        {
            const string variable = AutoUpdateHelper.UpdateRepositoryOverrideEnvironmentVariable;
            string previous = Environment.GetEnvironmentVariable(variable);
            try
            {
                Environment.SetEnvironmentVariable(variable, "PrefacedCorg/community");
                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.Arm64, UpdatePackageRuntime.FrameworkDependent);

                var groups = AutoUpdateHelper.GetChannelLineGroupsForVersion(UpdateChannel.Release, "1.8.1.7");
                AssertEqual(1, groups.Count, "test repository override should use only the fork GitHub line");
                Check(groups[0].VersionUrl.StartsWith(
                    "https://github.com/PrefacedCorg/community/raw/refs/heads/stable/",
                    StringComparison.OrdinalIgnoreCase),
                    "test repository version URL should target the fork");
                AssertEqual(
                    "https://api.github.com/repos/PrefacedCorg/community/releases",
                    AutoUpdateHelper.GetGithubReleasesApiUrl(UpdateChannel.Release),
                    "test repository GitHub API URL");

                var candidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates("1.8.1.6", groups);
                AssertEqual(
                    "https://github.com/PrefacedCorg/community/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6-arm64-net10.zip",
                    candidates[0].PackageUrl,
                    "test repository incremental package URL should keep the selected arm64 architecture");
            }
            finally
            {
                Environment.SetEnvironmentVariable(variable, previous);
            }
        }

        private static void IncrementalSourcesAndDeadMirrorsAreConfiguredCorrectly()
        {
            AssertEqual("InkCanvasForClass/community-release",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Release),
                "net10 stable channel uses community-release");
            AssertEqual("InkCanvasForClass/community-release",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Beta),
                "net10 beta channel uses community-release with its own branch pointer");
            AssertEqual("InkCanvasForClass/community-release",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Preview),
                "net10 preview channel uses community-release with its own branch pointer");

            foreach (UpdateChannel channel in Enum.GetValues(typeof(UpdateChannel)))
            {
                var policyGroups = AutoUpdateHelper.GetChannelLineGroupsForVersion(channel, "1.8.1.10");
                AssertEqual(4, policyGroups.Count,
                    $"{channel} policy-controlled route should use the four policy release mirrors");

                var groups = AutoUpdateHelper.GetChannelLineGroupsForVersion(channel, "1.8.1.7");
                Check(groups.All(group =>
                    !ContainsHost(group.VersionUrl, "bgithub.xyz") &&
                    !ContainsHost(group.VersionUrl, "kkgithub.com") &&
                    !ContainsHost(group.VersionUrl, "smart-teach.cn") &&
                    !ContainsHost(group.VersionUrl, "iccce.inkeys.top") &&
                    !ContainsHost(group.DownloadUrlFormat, "bgithub.xyz") &&
                    !ContainsHost(group.DownloadUrlFormat, "kkgithub.com") &&
                    !ContainsHost(group.DownloadUrlFormat, "smart-teach.cn") &&
                    !ContainsHost(group.DownloadUrlFormat, "iccce.inkeys.top") &&
                    !ContainsHost(group.LogUrl, "bgithub.xyz") &&
                    !ContainsHost(group.LogUrl, "kkgithub.com") &&
                    !ContainsHost(group.LogUrl, "smart-teach.cn") &&
                    !ContainsHost(group.LogUrl, "iccce.inkeys.top")),
                    $"{channel} channel still references a dead download source");

                foreach (string name in new[]
                         {
                             "GitHub主线", "cnb", "gh-proxy", "hk.gh-proxy", "cdn.gh-proxy", "edgeone.gh-proxy"
                         })
                {
                    var group = groups.Single(g => g.GroupName == name);
                    Check(group.SupportsIncrementalDownload,
                        $"{channel}/{name} should opt into Range incremental downloads");
                    Check(!string.IsNullOrWhiteSpace(group.VersionUrl),
                        $"{channel}/{name} should provide its own version probe URL");
                }

                var cnbGroup = groups.Single(g => g.GroupName == "cnb");
                string expectedBranch = channel == UpdateChannel.Release
                    ? "stable"
                    : channel == UpdateChannel.Beta ? "beta" : "preview";
                AssertEqual(
                    $"https://github.com/InkCanvasForClass/community-release/raw/refs/heads/{expectedBranch}/AutomaticUpdateVersionControl.txt",
                    groups.Single(g => g.GroupName == "GitHub主线").VersionUrl,
                    $"{channel} should read its dedicated channel version pointer");
                AssertEqual(
                    $"https://cnb.cool/InkCanvasForClass/community-release/-/git/raw/{expectedBranch}/AutomaticUpdateVersionControl.txt",
                    cnbGroup.VersionUrl,
                    $"{channel}/cnb should read its own channel version pointer");
                AssertEqual(
                    "https://cnb.cool/InkCanvasForClass/community-release/-/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                    cnbGroup.DownloadUrlFormat,
                    $"{channel}/cnb should download from the community-release release");
            }

            AssertEqual(
                "1.8.1.5",
                AutoUpdateHelper.ExtractHighestVersionFromCnbPageHtml(
                    "<html>" +
                    "<a>InkCanvasForClass.CE.1.7.18.9.zip</a>" +
                    "<a>InkCanvasForClass.CE.1.8.1.5-x64-net10.zip</a>" +
                    "<a>InkCanvasForClass.CE.1.8.1.4.zip</a>" +
                    "</html>"),
                "cnb release parsing should select the highest package version");

            var groupsInLatencyOrder = new List<AutoUpdateHelper.UpdateLineGroup>
            {
                new AutoUpdateHelper.UpdateLineGroup
                {
                    GroupName = "普通整包镜像",
                    DownloadUrlFormat = "https://example.test/InkCanvasForClass.CE.{0}.zip"
                },
                new AutoUpdateHelper.UpdateLineGroup
                {
                    GroupName = "gh-proxy",
                    DownloadUrlFormat = "https://gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                    SupportsIncrementalDownload = true
                }
            };
            var candidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates("1.8.1.6", groupsInLatencyOrder);
            AssertEqual(1, candidates.Count, "only the Range-capable group should produce incremental candidates");
            AssertEqual("gh-proxy", candidates[0].GroupName, "non-incremental faster line must be skipped");
            AssertEqual(
                "https://gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6-x64-net10.zip",
                candidates[0].PackageUrl,
                "incremental package URL");
            AssertEqual(
                "https://gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6.manifest.json",
                candidates[0].ManifestUrl,
                "incremental manifest URL");

            var cnbCandidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates("1.8.1.6", new[]
            {
                new AutoUpdateHelper.UpdateLineGroup
                {
                    GroupName = "cnb",
                    DownloadUrlFormat = "https://cnb.cool/InkCanvasForClass/community/-/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                    SupportsIncrementalDownload = true
                }
            });
            AssertEqual(1, cnbCandidates.Count, "cnb release assets should produce an incremental candidate");
            AssertEqual(
                "https://cnb.cool/InkCanvasForClass/community/-/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6-x64-net10.zip",
                cnbCandidates[0].PackageUrl,
                "cnb incremental package URL");
            AssertEqual(
                "https://cnb.cool/InkCanvasForClass/community/-/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6.manifest.json",
                cnbCandidates[0].ManifestUrl,
                "cnb incremental manifest URL");

            var mappingGroup = new AutoUpdateHelper.UpdateLineGroup
            {
                GroupName = "GitHub主线",
                DownloadUrlFormat =
                    "https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                SupportsIncrementalDownload = true
            };
            var mappedPackage = new VersionedUpdateManifest
            {
                SchemaVersion = 1,
                Version = "1.8.1.6",
                Branch = "net10",
                Architecture = "arm64",
                Runtime = "framework-dependent",
                PackageName = "arbitrary-renamed-arm64-package.zip",
                PackageSha256 = new string('a', 64),
                EntryPoint = "app-1.8.1.6/InkCanvasForClass.exe",
                Launcher = "InkCanvasForClass.exe"
            };
            AssertEqual(
                "https://github.com/InkCanvasForClass/community/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6.manifest.json",
                AutoUpdateHelper.BuildUnifiedManifestUrlFromGroup(mappingGroup, "1.8.1.6"),
                "manifest URL is derived from the release directory instead of the ZIP file name");
            AssertEqual(
                "https://github.com/InkCanvasForClass/community/releases/download/1.8.1.6/arbitrary-renamed-arm64-package.zip",
                AutoUpdateHelper.BuildPackageUrlForGroup(
                    mappingGroup,
                    "1.8.1.6",
                    mappedPackage.PackageName),
                "package URL uses the mapped asset name");
            var mappedCandidates = AutoUpdateHelper.BuildIncrementalDownloadCandidates(
                "1.8.1.6",
                new[] { mappingGroup },
                mappedPackage);
            AssertEqual(
                "https://github.com/InkCanvasForClass/community/releases/download/1.8.1.6/arbitrary-renamed-arm64-package.zip",
                mappedCandidates[0].PackageUrl,
                "mapped incremental candidate keeps the arbitrary package name");
            AssertEqual(
                "https://github.com/InkCanvasForClass/community/releases/download/1.8.1.6/InkCanvasForClass.CE.1.8.1.6.manifest.json",
                mappedCandidates[0].ManifestUrl,
                "mapped incremental candidate keeps the unified manifest URL");

            var primary = new AutoUpdateHelper.UpdateLineGroup
            {
                GroupName = "GitHub Releases API",
                DownloadUrlFormat = "https://github.com/example/release.zip",
                SupportsIncrementalDownload = true
            };
            var ordered = AutoUpdateHelper.BuildDownloadGroupOrder(primary, groupsInLatencyOrder);
            Check(ReferenceEquals(primary, ordered[0]), "primary line must remain first for incremental and full downloads");
            Check(ordered.Count == 3, "full fallback order should retain all other available groups");
        }

        private static bool ContainsHost(string url, string host)
        {
            return !string.IsNullOrEmpty(url) &&
                   url.IndexOf(host, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Select(
            UpdatePackageDotNetVersion dotnet,
            UpdatePackageArchitecture architecture,
            UpdatePackageRuntime runtime)
        {
            var settings = new Settings();
            settings.Startup.UpdatePackageDotNetVersion = dotnet;
            settings.Startup.UpdatePackageArchitecture = architecture;
            settings.Startup.UpdatePackageRuntime = runtime;
            SettingsManager.Settings = settings;
        }

        private static JObject CreateRelease(string version, string name, params string[] assetNames)
        {
            var assets = new JArray(assetNames.Select(assetSuffix =>
            {
                string assetName = $"InkCanvasForClass.CE.{assetSuffix}";
                return new JObject
                {
                    ["name"] = assetName,
                    ["browser_download_url"] = $"https://example.test/{assetName}"
                };
            }));
            return new JObject
            {
                ["tag_name"] = version,
                ["name"] = name,
                ["assets"] = assets
            };
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!Equals(expected, actual))
                throw new InvalidOperationException($"{message}: expected '{expected}', actual '{actual}'");
        }
    }
}
