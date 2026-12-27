using System;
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
                AssertEqual(true, AutoUpdateHelper.IsRunningNet10Build(),
                    "net10 migration build identity must come from the compiled target");
                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("v1.8.1.5"), "net10 x64 framework-dependent file name");
                AssertEqual(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip?download=1",
                    AutoUpdateHelper.AppendUpdatePackageSuffixBeforeZipExtension(
                        "https://example.test/InkCanvasForClass.CE.1.8.1.5.zip?download=1"),
                    "net10 x64 mirror URL");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 ignores legacy self-contained selection");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x86 framework-dependent file name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x86 always uses framework-dependent name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.Arm64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-arm64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 arm64 framework-dependent file name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual(null, AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(
                    CreateRelease("1.8.1.4", "ICC CE 1.8.1.4 (.NET 6)", "1.8.1.4-x64.zip")),
                    "net10 must reject an unmarked net6 package");

                var legacyNet10Release = CreateRelease("1.8.1.2", "ICC CE 1.8.1.2 (.NET 10)", "1.8.1.2-x64.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.2-x64.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(legacyNet10Release),
                    "legacy .NET 10 unmarked assets remain compatible");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                var combined = CreateRelease("1.8.1.5", "ICC CE 1.8.1.5 (.NET 10)",
                    "1.8.1.5-x64-selfcontained.zip", "1.8.1.5-x64-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "net10 selects the marked asset in a combined release");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-selfcontained.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "net6 selects the compatible asset in a combined release");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                var fallback = CreateRelease("1.8.1.5", "ICC CE 1.8.1.5 (.NET 10)",
                    "1.8.1.5-x64.zip", "1.8.1.5-x64-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(fallback),
                    "net10 ignores legacy runtime selection in favor of marked packages");

                var strictMigration = CreateRelease("1.8.1.7", "ICC CE 1.8.1.7 (.NET 10)",
                    "1.8.1.7-x64-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.7-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(strictMigration),
                    "1.8.1.7 migration release selects its strict net10 package");

                AssertEqual(false, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.4-x64.zip",
                    "ICC CE 1.8.1.4 (.NET 6)", "This build targets .NET 6"),
                    "smart update for net10 must reject a .NET 6 result");
                AssertEqual(true, AutoUpdateHelper.IsUpdatePayloadCompatibleWithSelectedBranch(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    "ICC CE 1.8.1.5", null),
                    "smart update accepts a URL marked with -net10");

                AssertEqual(true, AutoUpdateHelper.IsRuntimeRepairRequiredFor(false, "net10"),
                    "net6 build with net10 selected requires automatic runtime repair");
                AssertEqual(false, AutoUpdateHelper.IsRuntimeRepairRequiredFor(false, "net6"),
                    "net6 build with net6 selected does not require repair");
                AssertEqual(false, AutoUpdateHelper.IsRuntimeRepairRequiredFor(true, "net10"),
                    "net10 build with net10 selected does not require repair");
                AssertEqual(false, AutoUpdateHelper.IsRuntimeRepairRequiredFor(true, "net6"),
                    "net10 build is not automatically downgraded");

                ReleaseChannelMigrationTests();
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void ReleaseChannelMigrationTests()
        {
            AssertEqual(0,
                AutoUpdateHelper.CompareReleaseVersions(AutoUpdateHelper.GetCurrentReleaseVersion(), "1.8.1.7"),
                "1.8.1.7 must identify itself as the current migration release");
            Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);

            AssertEqual(true,
                AutoUpdateHelper.CompareReleaseVersions("1.8.1.7-preview2", "1.8.1.7-preview1") > 0,
                "preview sequence must increase within one base version");
            AssertEqual(true,
                AutoUpdateHelper.CompareReleaseVersions("1.8.1.7-preview3", "1.8.1.7-beta2") > 0,
                "preview sequence must order after beta at the same shared sequence");
            AssertEqual(true,
                AutoUpdateHelper.CompareReleaseVersions("1.8.1.7", "1.8.1.7-preview1") > 0,
                "stable must rank above preview at the same base version");
            AssertEqual("InkCanvasForClass.CE.1.8.1.7-preview1-x64-net10.zip",
                AutoUpdateHelper.GetUpdateZipFileName("1.8.1.7-preview1"),
                "pre-release suffix must be preserved in package names");

            var previewRelease = CreateRelease(
                "1.8.1.7-preview1",
                "ICC CE 1.8.1.7-preview1 (Preview / .NET 10)",
                "1.8.1.7-preview1-x64-net10.zip");
            previewRelease["draft"] = false;
            previewRelease["prerelease"] = true;
            previewRelease["body"] = "<!-- icc-update-channel: preview -->\nPreview notes";
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(previewRelease, UpdateChannel.Preview),
                "preview channel accepts a marked preview release");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(previewRelease, UpdateChannel.Beta),
                "beta channel must reject a preview release");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(previewRelease, UpdateChannel.Release),
                "stable channel must reject a preview release");
            AssertEqual(UpdateChannel.Preview,
                AutoUpdateHelper.TryGetGithubReleaseChannelMarker(previewRelease),
                "preview marker should be parsed");
            AssertEqual(
                "https://example.test/InkCanvasForClass.CE.1.8.1.7-preview1-x64-net10.zip",
                AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(previewRelease),
                "preview release should select the net10 package");

            var futurePreview = CreateRelease(
                "1.8.1.8-preview1",
                "ICC CE 1.8.1.8-preview1 (Preview / .NET 10)",
                "1.8.1.8-preview1-x64-net10.zip");
            futurePreview["draft"] = false;
            futurePreview["prerelease"] = true;
            futurePreview["body"] = "<!-- icc-update-channel: preview -->\nFuture preview notes";
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(futurePreview, UpdateChannel.Preview),
                "1.8.1.7 Preview must accept the marked 1.8.1.8-preview1 release");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(futurePreview, UpdateChannel.Release),
                "1.8.1.8-preview1 must not enter stable");
            AssertEqual(true,
                AutoUpdateHelper.CompareReleaseVersions("1.8.1.8-preview1", "1.8.1.7") > 0,
                "1.8.1.8-preview1 must rank above 1.8.1.7");
            AssertEqual(
                "https://example.test/InkCanvasForClass.CE.1.8.1.8-preview1-x64-net10.zip",
                AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(futurePreview),
                "1.8.1.7 Preview must select the strict net10 package for 1.8.1.8-preview1");

            var hiddenStableRelease = CreateRelease(
                "1.8.1.8",
                "ICC CE 1.8.1.8 (.NET 10)",
                "1.8.1.8-x64-net10.zip");
            hiddenStableRelease["draft"] = false;
            hiddenStableRelease["prerelease"] = true;
            hiddenStableRelease["body"] = "<!-- icc-update-channel: stable -->\nFuture stable notes";
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(hiddenStableRelease, UpdateChannel.Release),
                "stable channel must reject a prerelease even with a stable marker");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(hiddenStableRelease, UpdateChannel.Beta),
                "beta channel must reject a stable-marked release");

            var betaRelease = CreateRelease(
                "1.8.1.7-beta1",
                "ICC CE 1.8.1.7-beta1 (Beta / .NET 10)",
                "1.8.1.7-beta1-x64-net10.zip");
            betaRelease["draft"] = false;
            betaRelease["prerelease"] = true;
            betaRelease["body"] = "<!-- icc-update-channel: beta -->\nBeta notes";
            AssertEqual(true,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(betaRelease, UpdateChannel.Beta),
                "beta channel accepts a marked beta release");
            AssertEqual(false,
                AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(betaRelease, UpdateChannel.Preview),
                "preview channel must reject a beta release");

            AssertEqual("InkCanvasForClass/community",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Release),
                "net10 stable migration reads community");
            AssertEqual("InkCanvasForClass/community-update",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Beta),
                "net10 beta uses community-update");
            AssertEqual("InkCanvasForClass/community-update",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Preview),
                "net10 preview uses community-update");
            Check(AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Preview)[0].VersionUrl.Contains(
                "/community-update/raw/refs/heads/preview/"), "net10 preview pointer branch");
            Check(AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Beta)[0].VersionUrl.Contains(
                "/community-update/raw/refs/heads/beta/"), "net10 beta pointer branch");
            Check(AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Release)[0].VersionUrl.Contains(
                "/community/raw/refs/heads/net10/"), "net10 stable pointer branch");

            Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
            AssertEqual("InkCanvasForClass/community-beta",
                AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Preview),
                "legacy net6 preview still uses community-beta");
            Check(AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Preview)[0].VersionUrl.Contains(
                "/community-beta/raw/refs/heads/net6/"), "legacy net6 preview pointer branch");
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

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
