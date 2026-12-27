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
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "bridge forces the net10 framework-dependent package");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "strict net10 x86 file name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "bridge forces net10 x86 framework-dependent package");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-net6.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net6 bridge always selects the framework-dependent package");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.7-x64-net6.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.7"), "net6 x64 file name carries runtime marker");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X86, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.7-x86-net6.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.7"), "net6 x86 file name carries runtime marker");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual(null, AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(
                    CreateRelease("1.8.1.4", "ICC CE 1.8.1.4 (.NET 6)", "1.8.1.4-x64.zip")),
                    "net10 must reject an unmarked net6 package");

                var legacyNet10Release = CreateRelease("1.8.1.2", "ICC CE 1.8.1.2 (.NET 10)", "1.8.1.2-x64.zip");
                AssertEqual(true, AutoUpdateHelper.ReleaseTitleExplicitlyTargetsNet10(legacyNet10Release),
                    "legacy release title should be recognized as .NET 10");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.2-x64.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(legacyNet10Release),
                    "legacy .NET 10 unmarked assets remain compatible");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                var combined = CreateRelease("1.8.1.5", "ICC CE 1.8.1.5 (.NET 10)",
                    "1.8.1.5-x64-selfcontained.zip", "1.8.1.5-x64-selfcontained-net10.zip",
                    "1.8.1.5-x64.zip", "1.8.1.5-x64-net10.zip", "1.8.1.5-x64-net6.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "bridge selects the strict framework-dependent net10 asset in a combined release");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net6.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(combined),
                    "net6 bridge selects the strict framework-dependent asset in a combined release");

                var strictNet6Release = CreateRelease("1.8.1.7", "ICC CE 1.8.1.7 (.NET 6)",
                    "1.8.1.7-x64-net6.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.7-x64-net6.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(strictNet6Release),
                    "net6 bridge recognizes strict 1.8.1.7+ package names");

                var stableMarker = "<!-- icc-update-channel: stable -->";
                var previewMarker = "<!-- icc-update-channel: preview -->";
                strictNet6Release["body"] = stableMarker;
                strictNet6Release["prerelease"] = false;
                AssertEqual(true,
                    AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(strictNet6Release, UpdateChannel.Preview),
                    "net6 ignores non-stable channel selections");
                var markedPreview = CreateRelease("1.8.1.7-preview1", "ICC CE 1.8.1.7 (Preview / .NET 10)",
                    "1.8.1.7-preview1-x64-net10.zip");
                markedPreview["body"] = previewMarker;
                markedPreview["prerelease"] = true;
                AssertEqual(false,
                    AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(markedPreview, UpdateChannel.Preview),
                    "net6 must never accept a preview-only release");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass/community",
                    AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Release),
                    "net6 reads stable migration releases from community");
                AssertEqual(UpdateChannel.Release,
                    AutoUpdateHelper.GetEffectiveUpdateChannel(UpdateChannel.Beta),
                    "net6 normalizes any channel selection to stable");
                var net6Groups = AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Preview);
                AssertEqual(true,
                    net6Groups.All(group =>
                        group.VersionUrl.Contains("InkCanvasForClass/community/") &&
                        group.VersionUrl.Contains("/net6/AutomaticUpdateVersionControl.txt")),
                    "net6 bridge only reads community/net6");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass/community-update",
                    AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Preview),
                    "preview repository lookup targets community-update");
                AssertEqual("InkCanvasForClass/community",
                    AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Release),
                    "bridge net10 stable handoff reads .7 from community");
                AssertEqual(UpdateChannel.Preview,
                    AutoUpdateHelper.GetEffectiveUpdateChannel(UpdateChannel.Preview),
                    "bridge net10 handoff preserves the preview channel");
                AssertEqual(UpdateChannel.Beta,
                    AutoUpdateHelper.GetEffectiveUpdateChannel(UpdateChannel.Beta),
                    "bridge net10 handoff preserves the beta channel");
                var repairPreviewGroups = AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Preview);
                AssertEqual(true,
                    repairPreviewGroups.Where(group => !string.IsNullOrEmpty(group.VersionUrl)).All(group =>
                        group.VersionUrl.Contains("InkCanvasForClass/community-update/") &&
                        group.VersionUrl.Contains("/preview/AutomaticUpdateVersionControl.txt")),
                    "bridge net10 handoff reads the community-update preview pointer");
                var migrationStableGroups = AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Release);
                AssertEqual(true,
                    migrationStableGroups.Where(group => !string.IsNullOrEmpty(group.VersionUrl)).All(group =>
                        group.VersionUrl.Contains("InkCanvasForClass/community/") &&
                        group.VersionUrl.Contains("/net10/AutomaticUpdateVersionControl.txt")),
                    "bridge net10 stable handoff reads the community/net10 pointer");

                var migrationPreview = CreateRelease("1.8.1.8-preview1", "ICC CE 1.8.1.8-preview1 (Preview / .NET 10)",
                    "1.8.1.8-preview1-x64-net10.zip");
                migrationPreview["draft"] = false;
                migrationPreview["prerelease"] = true;
                migrationPreview["body"] = "<!-- icc-update-channel: preview -->\nPreview notes";
                AssertEqual(true,
                    AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(migrationPreview, UpdateChannel.Preview),
                    "bridge net10 handoff accepts the future marked preview migration release");
                AssertEqual(false,
                    AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(migrationPreview, UpdateChannel.Release),
                    "future preview migration release must not enter stable");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.8-preview1-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(migrationPreview),
                    "future preview migration release selects the strict net10 package");
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.8-preview2", "1.8.1.8-preview1") > 0,
                    "preview sequence must increase within one base version");
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.8", "1.8.1.8-preview1") > 0,
                    "stable must rank above preview at the same base version");
                AssertEqual(true,
                    AutoUpdateHelper.CompareReleaseVersions("1.8.1.8-preview1", "1.8.1.7") > 0,
                    "the future preview must rank above the migration bridge");
                AssertEqual("InkCanvasForClass.CE.1.8.1.8-preview1-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.8-preview1"),
                    "preview suffix must be preserved in the migration package name");

                Select(UpdatePackageDotNetVersion.Auto, UpdatePackageArchitecture.X64, UpdatePackageRuntime.Auto);
                AssertEqual("net10", AutoUpdateHelper.GetUpdateBranch(),
                    "1.8.1.6 bridge Auto resolves to net10");
                AssertEqual(true, AutoUpdateHelper.IsRuntimeRepairRequired(),
                    "1.8.1.6 bridge Auto requests the net10 handoff");
                AssertEqual("InkCanvasForClass.CE.1.8.1.7-x64-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.7"),
                    "Auto handoff selects the strict 1.8.1.7 net10 asset");
                AssertEqual("InkCanvasForClass/community-update",
                    AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Preview),
                    "Auto preview handoff uses community-update");
                AssertEqual("InkCanvasForClass/community",
                    AutoUpdateHelper.GetGithubReleaseRepository(UpdateChannel.Release),
                    "Auto stable handoff uses community for .7");
                AssertEqual(UpdateChannel.Preview,
                    AutoUpdateHelper.GetEffectiveUpdateChannel(UpdateChannel.Preview),
                    "Auto handoff preserves Preview for future preview releases");
                var autoPreviewGroups = AutoUpdateHelper.GetChannelLineGroupsForCurrentBranch(UpdateChannel.Preview);
                AssertEqual(true,
                    autoPreviewGroups.Where(group => !string.IsNullOrEmpty(group.VersionUrl)).All(group =>
                        group.VersionUrl.Contains("InkCanvasForClass/community-update/") &&
                        group.VersionUrl.Contains("/preview/AutomaticUpdateVersionControl.txt")),
                    "Auto + Preview reads the community-update preview pointer");
                AssertEqual(true,
                    AutoUpdateHelper.IsGithubReleaseEligibleForCurrentChannel(migrationPreview, UpdateChannel.Preview),
                    "Auto + Preview accepts the future 1.8.1.8 preview release");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                var fallback = CreateRelease("1.8.1.5", "ICC CE 1.8.1.5 (.NET 10)",
                    "1.8.1.5-x64.zip", "1.8.1.5-x64-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-net10.zip",
                    AutoUpdateHelper.PickBrowserDownloadUrlFromRelease(fallback),
                    "self-contained fallback stays on the same runtime branch");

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
            }
            finally
            {
                SettingsManager.Settings = previousSettings;
            }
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
