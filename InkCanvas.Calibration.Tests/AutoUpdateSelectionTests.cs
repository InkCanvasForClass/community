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
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-selfcontained-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x64 self-contained file name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.FrameworkDependent);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x86 framework-dependent file name");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X86, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x86-selfcontained-net10.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net10 x86 self-contained file name");

                Select(UpdatePackageDotNetVersion.Net6, UpdatePackageArchitecture.X64, UpdatePackageRuntime.SelfContained);
                AssertEqual("InkCanvasForClass.CE.1.8.1.5-x64-selfcontained.zip",
                    AutoUpdateHelper.GetUpdateZipFileName("1.8.1.5"), "net6 file name stays compatible");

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
                    "1.8.1.5-x64-selfcontained.zip", "1.8.1.5-x64-selfcontained-net10.zip");
                AssertEqual("https://example.test/InkCanvasForClass.CE.1.8.1.5-x64-selfcontained-net10.zip",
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

                var releaseRepositories = AutoUpdateHelper.GetGithubReleaseHistoryRepositories(UpdateChannel.Release);
                AssertEqual(true, releaseRepositories.Contains("InkCanvasForClass/community"),
                    "history includes the legacy community repository");
                AssertEqual(true, releaseRepositories.Contains("InkCanvasForClass/community-release"),
                    "history includes the policy release repository");

                Select(UpdatePackageDotNetVersion.Net10, UpdatePackageArchitecture.X64, UpdatePackageRuntime.FrameworkDependent);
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
