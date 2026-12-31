using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Pages;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Controls;

namespace InkCanvas.Calibration.Tests
{
    internal static class VersionedUpdateTests
    {
        public static void RunAll()
        {
            ResolveRootPathHandlesExplicitAndVersionedLayouts();
            LegacyDefaultAutoSavedStrokesLocationDetectionWorks();
            DataLayoutMigrationMovesLegacyDirectories();
            ManifestValidationRejectsUnsafeOrMismatchedPackages();
            BuildPlanOnlyDownloadsChangedFiles();
            ArchiveRangeExtractionMatchesZipEntry();
            StageVersionOnlyRequestsChangedArchiveEntries();
            StageVersionReusesAnAlreadyInstalledTargetWithoutDownload();
            StageVersionAndLayoutUpdateSupportsInPlaceSameVersionRepair();
            DownloadArchiveEntryRetriesTransientRangeFailure();
            ProcessProtectionExcludesVersionedUpdateDirectory();
            PreparedInstallAndStateFilesRoundTrip();
            VersionFormatterFormatsModernAndLegacyMetadata();
            TelemetryVersionPreservesPrereleaseChannel();
            AboutPageDisplaysAssemblyVersionWithCommit();
            UpdatePayloadValidationRejectsIncompletePackages();
            RetainedOldVersionsSettingIsClamped();
            InstalledVersionsListAndCleanupRespectRetentionAndProtection();
            InstalledVersionCleanupKeepZeroStillProtectsActiveAndPending();
            InstalledVersionsIgnoreIncompleteAndMismatchedDirectories();
            UpdateInstallGateRejectsConcurrentOwners();
            InstalledVersionSwitchPreparesTransactionWithoutDownload();
            LayoutUpdateCommandSwitchesStateAndLauncher();
            ManifestUrlDerivesFromPackageAsset();
            UnifiedManifestSelectsMatchingPackage();
            UnifiedManifestFetchesMatchingPackage();
        }

        private static void ResolveRootPathHandlesExplicitAndVersionedLayouts()
        {
            string baseDir = CreateCaseDirectory("paths");
            string installRoot = Path.Combine(baseDir, "install");
            string explicitDataRoot = Path.Combine(baseDir, "explicit-data");
            string versionDir = Path.Combine(installRoot, "app-1.8.1.6");
            string bootstrapDir = Path.Combine(
                installRoot,
                "runtimes",
                "_icc_bootstrap",
                "app-1.8.1.6");
            Directory.CreateDirectory(versionDir);
            Directory.CreateDirectory(bootstrapDir);

            AssertEqual(
                AppPaths.NormalizeDirectory(explicitDataRoot),
                AppPaths.ResolveRootPath(new[] { "--data-root=" + explicitDataRoot }, versionDir),
                "explicit --data-root must win");
            AssertEqual(
                Path.Combine(AppPaths.NormalizeDirectory(installRoot), "data"),
                AppPaths.ResolveRootPath(Array.Empty<string>(), versionDir),
                "app-<version> runtime should resolve root/data");
            AssertEqual(
                Path.Combine(AppPaths.NormalizeDirectory(installRoot), "data"),
                AppPaths.ResolveRootPath(Array.Empty<string>(), bootstrapDir),
                "bootstrap runtime should also resolve root/data");
            AssertEqual(
                AppPaths.NormalizeDirectory(installRoot),
                AppPaths.ResolveInstallRoot(Array.Empty<string>(), versionDir),
                "app-<version> runtime resolves install root");
        }

        private static void LegacyDefaultAutoSavedStrokesLocationDetectionWorks()
        {
            string baseDir = CreateCaseDirectory("legacy-saves-path");
            string installRoot = Path.Combine(baseDir, "install");
            string dataRoot = Path.Combine(installRoot, "data");
            string legacySaves = Path.Combine(installRoot, "Saves");
            string newSaves = Path.Combine(dataRoot, "Saves");
            string customSaves = Path.Combine(baseDir, "CustomBoards");

            AssertEqual(true,
                AppPaths.IsLegacyDefaultAutoSavedStrokesLocation(legacySaves, installRoot, dataRoot),
                "versioned layout must detect installRoot\\Saves as legacy default");
            AssertEqual(true,
                AppPaths.IsLegacyDefaultAutoSavedStrokesLocation(legacySaves + Path.DirectorySeparatorChar, installRoot, dataRoot),
                "trailing separator must still match legacy default Saves");
            AssertEqual(false,
                AppPaths.IsLegacyDefaultAutoSavedStrokesLocation(newSaves, installRoot, dataRoot),
                "data\\Saves is already migrated");
            AssertEqual(false,
                AppPaths.IsLegacyDefaultAutoSavedStrokesLocation(customSaves, installRoot, dataRoot),
                "user custom save path must not be overwritten");
            AssertEqual(false,
                AppPaths.IsLegacyDefaultAutoSavedStrokesLocation(legacySaves, installRoot, installRoot),
                "flat layout where installRoot == dataRoot must keep root Saves");
        }

        private static void DataLayoutMigrationMovesLegacyDirectories()
        {
            string root = CreateCaseDirectory("data-layout");
            WriteTestFile(Path.Combine(root, "Plugins", "Demo", "manifest.json"), "plugin");
            WriteTestFile(Path.Combine(root, "Plugins", "Legacy.dll"), "legacy-dll");
            WriteTestFile(Path.Combine(root, "PluginConfigs", "Demo", "config.json"), "config");
            WriteTestFile(Path.Combine(root, "PluginPackages", "Demo.icpx"), "package");
            WriteTestFile(Path.Combine(root, "PluginMarketCache", "index.json"), "cache");
            WriteTestFile(Path.Combine(root, "PluginLogs", "Demo", "2026-01-01.log"), "plugin-log");
            WriteTestFile(Path.Combine(root, "PluginLogs", "flat.log"), "flat-plugin-log");
            WriteTestFile(Path.Combine(root, "Logs", "Log_old.txt"), "app-log");
            WriteTestFile(Path.Combine(root, "Logs", "MemoryBreakdown_old.txt"), "diagnostic-log");
            WriteTestFile(Path.Combine(root, "Logs", "BarTrace_old.log"), "bar-trace");
            WriteTestFile(Path.Combine(root, "Log.txt"), "legacy-log");
            WriteTestFile(Path.Combine(root, "Crashes", "Crash_old.txt"), "crash-log");

            DataLayoutMigrator.EnsureMigrated(root);

            AssertEqual("plugin",
                File.ReadAllText(Path.Combine(root, "Plugins", "Installed", "Demo", "manifest.json")),
                "installed plugin directory moved");
            AssertEqual("legacy-dll",
                File.ReadAllText(Path.Combine(root, "Plugins", "Installed", "Legacy.dll")),
                "legacy root plugin DLL moved");
            AssertEqual("config",
                File.ReadAllText(Path.Combine(root, "Plugins", "Configs", "Demo", "config.json")),
                "plugin config moved");
            AssertEqual("package",
                File.ReadAllText(Path.Combine(root, "Plugins", "Packages", "Demo.icpx")),
                "plugin package moved");
            AssertEqual("cache",
                File.ReadAllText(Path.Combine(root, "Plugins", "Cache", "index.json")),
                "plugin market cache moved");
            AssertEqual("plugin-log",
                File.ReadAllText(Path.Combine(root, "Logs", "Plugins", "Demo", "2026-01-01.log")),
                "plugin log moved");
            AssertEqual("flat-plugin-log",
                File.ReadAllText(Path.Combine(root, "Logs", "Plugins", "flat", "flat.log")),
                "legacy flat plugin log moved into its plugin directory");
            AssertEqual("app-log",
                File.ReadAllText(Path.Combine(root, "Logs", "App", "Log_old.txt")),
                "app log moved");
            AssertEqual("legacy-log",
                File.ReadAllText(Path.Combine(root, "Logs", "App", "Log.txt")),
                "root Log.txt moved");
            AssertEqual("diagnostic-log",
                File.ReadAllText(Path.Combine(root, "Logs", "Diagnostics", "MemoryBreakdown_old.txt")),
                "memory report moved");
            AssertEqual("bar-trace",
                File.ReadAllText(Path.Combine(root, "Logs", "Diagnostics", "BarTrace_old.log")),
                "bar trace moved");
            AssertEqual("crash-log",
                File.ReadAllText(Path.Combine(root, "Logs", "Crashes", "Crash_old.txt")),
                "crash log moved");

            foreach (string legacy in new[] { "PluginConfigs", "PluginPackages", "PluginMarketCache", "PluginLogs", "Crashes" })
            {
                Check(!Directory.Exists(Path.Combine(root, legacy)),
                    $"legacy directory should be removed: {legacy}");
            }

            WriteTestFile(Path.Combine(root, "Plugins", "Configs", "Demo", "config.json"), "new-config");
            WriteTestFile(Path.Combine(root, "PluginConfigs", "Demo", "config.json"), "old-config");
            DataLayoutMigrator.EnsureMigrated(root);
            DataLayoutMigrator.EnsureMigrated(root);

            AssertEqual("new-config",
                File.ReadAllText(Path.Combine(root, "Plugins", "Configs", "Demo", "config.json")),
                "existing migrated config must not be overwritten");
            string conflictsRoot = Path.Combine(root, "Update", "layout-migration-conflicts");
            Check(Directory.Exists(conflictsRoot) &&
                  Directory.GetFiles(conflictsRoot, "config.json", SearchOption.AllDirectories)
                      .Any(path => File.ReadAllText(path) == "old-config"),
                "conflicting legacy file should be preserved in the conflict directory");
        }

        private static void WriteTestFile(string path, string content)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, content);
        }

        private static string WriteCompleteFakeAppDirectory(
            string installRoot,
            string version,
            string contentPrefix = null)
        {
            string appDirectory = AppPaths.GetVersionedAppDirectory(installRoot, version);
            Directory.CreateDirectory(appDirectory);
            string prefix = contentPrefix ?? version;
            WriteTestFile(
                Path.Combine(appDirectory, "InkCanvasForClass.exe"),
                "fake-entry-" + prefix);
            WriteTestFile(
                Path.Combine(appDirectory, "InkCanvasForClass.dll"),
                "fake-library-" + prefix);
            WriteTestFile(
                Path.Combine(appDirectory, "InkCanvasForClass.runtimeconfig.json"),
                "{\"runtimeOptions\":{\"tfm\":\"net10.0\"}}");
            WriteTestFile(
                Path.Combine(appDirectory, "InkCanvasForClass.deps.json"),
                "{\"runtimeTarget\":{\"name\":\"" + prefix + "\"}}");
            return appDirectory;
        }

        private static void ManifestValidationRejectsUnsafeOrMismatchedPackages()
        {
            var manifest = CreateValidManifest("1.8.1.6");
            AssertEqual(
                true,
                manifest.TryValidate("1.8.1.6", "net10", "x64", "self-contained", out _),
                "valid manifest");

            var arm64Manifest = CreateValidManifest("1.8.1.6");
            arm64Manifest.Architecture = "arm64";
            arm64Manifest.Runtime = "framework-dependent";
            arm64Manifest.PackageName = "InkCanvasForClass.CE.1.8.1.6-arm64-net10.zip";
            AssertEqual(
                true,
                arm64Manifest.TryValidate("1.8.1.6", "net10", "arm64", "framework-dependent", out _),
                "valid arm64 manifest");

            var wrongBranch = CreateValidManifest("1.8.1.6");
            wrongBranch.Branch = "net6";
            AssertEqual(
                false,
                wrongBranch.TryValidate("1.8.1.6", "net10", "x64", "self-contained", out string branchError),
                "branch mismatch");
            Check(branchError.Contains("分支"), "branch mismatch error should be descriptive");

            var wrongRuntime = CreateValidManifest("1.8.1.6");
            wrongRuntime.Runtime = "framework-dependent";
            AssertEqual(
                false,
                wrongRuntime.TryValidate("1.8.1.6", "net10", "x64", "self-contained", out _),
                "runtime mismatch");

            var traversal = CreateValidManifest("1.8.1.6");
            traversal.Files[1].Path = "app-1.8.1.6/../../Configs/Settings.json";
            AssertEqual(
                false,
                traversal.TryValidate("1.8.1.6", "net10", "x64", "self-contained", out _),
                "path traversal");

            var sharedDataWrite = CreateValidManifest("1.8.1.6");
            sharedDataWrite.Files[1].Path = "Configs/Settings.json";
            AssertEqual(
                false,
                sharedDataWrite.TryValidate("1.8.1.6", "net10", "x64", "self-contained", out _),
                "manifest must not write persistent data directories");

            var missingLauncher = CreateValidManifest("1.8.1.6");
            missingLauncher.Files.RemoveAll(f => f.Path == "InkCanvasForClass.exe");
            AssertEqual(
                false,
                missingLauncher.TryValidate("1.8.1.6", "net10", "x64", "self-contained", out _),
                "launcher is required");
        }

        private static void BuildPlanOnlyDownloadsChangedFiles()
        {
            string root = CreateCaseDirectory("plan");
            string currentRuntime = Path.Combine(root, "app-1.8.1.5");
            Directory.CreateDirectory(currentRuntime);

            string launcherPath = AppPaths.GetLauncherPath(root);
            string stablePath = Path.Combine(currentRuntime, "Stable.dll");
            string changedPath = Path.Combine(currentRuntime, "Changed.dll");
            File.WriteAllText(launcherPath, "launcher");
            File.WriteAllText(stablePath, "stable");
            File.WriteAllText(changedPath, "changed-old");

            var manifest = CreateValidManifest("1.8.1.6");
            manifest.Files.Clear();
            manifest.Files.Add(CreateFile("InkCanvasForClass.exe", "InkCanvasForClass.exe", launcherPath));
            manifest.Files.Add(CreateFile(
                "app-1.8.1.6/Stable.dll",
                "runtimes/_icc_bootstrap/app-1.8.1.6/Stable.dll",
                stablePath));
            manifest.Files.Add(CreateFile(
                "app-1.8.1.6/Changed.dll",
                "runtimes/_icc_bootstrap/app-1.8.1.6/Changed.dll",
                changedPath,
                "changed-new"));
            manifest.Files.Add(CreateFile(
                "app-1.8.1.6/New.dll",
                "runtimes/_icc_bootstrap/app-1.8.1.6/New.dll",
                null,
                "new"));

            string stagingRoot = Path.Combine(root, "Update", "staging", "case");
            var plan = VersionedUpdatePlan.Build(
                manifest,
                root,
                currentRuntime,
                Path.Combine(stagingRoot, "app"),
                Path.Combine(stagingRoot, "launcher.exe"));

            AssertEqual(
                VersionedUpdateFileAction.Unchanged,
                plan.Files.Single(f => f.Entry.Path == "InkCanvasForClass.exe").Action,
                "unchanged launcher");
            AssertEqual(
                VersionedUpdateFileAction.ReuseCurrentRuntime,
                plan.Files.Single(f => f.Entry.Path.EndsWith("Stable.dll")).Action,
                "unchanged DLL reused locally");
            AssertEqual(
                VersionedUpdateFileAction.Download,
                plan.Files.Single(f => f.Entry.Path.EndsWith("Changed.dll")).Action,
                "changed DLL downloaded");
            AssertEqual(
                VersionedUpdateFileAction.Download,
                plan.Files.Single(f => f.Entry.Path.EndsWith("New.dll")).Action,
                "new DLL downloaded");
            AssertEqual(2, plan.DownloadCount, "only two changed files need download");
            AssertEqual(1, plan.ReusedCount, "one unchanged runtime file reused");
        }

        private static void ArchiveRangeExtractionMatchesZipEntry()
        {
            string root = CreateCaseDirectory("range");
            string zipPath = Path.Combine(root, "package.zip");
            string destination = Path.Combine(root, "extracted", "Payload.dll");
            byte[] content = Enumerable.Range(0, 96 * 1024)
                .Select(i => (byte)((i * 31 + (i >> 3)) & 0xff))
                .ToArray();

            using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry(
                    "app-1.8.1.6/Payload.dll",
                    CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(content, 0, content.Length);
            }

            byte[] zipBytes = File.ReadAllBytes(zipPath);
            ushort method = BitConverter.ToUInt16(zipBytes, 8);
            ushort nameLength = BitConverter.ToUInt16(zipBytes, 26);
            ushort extraLength = BitConverter.ToUInt16(zipBytes, 28);
            long compressedSize = BitConverter.ToUInt32(zipBytes, 18);
            long size = BitConverter.ToUInt32(zipBytes, 22);
            long dataOffset = 30 + nameLength + extraLength;
            AssertEqual(8, (int)method, "test package should use Deflate");
            Check(compressedSize > 0 && compressedSize < size, "test entry should be compressed");

            var handler = new RangeResponseHandler(zipBytes);
            using var client = new HttpClient(handler);
            var manifestFile = new VersionedUpdateFile
            {
                ArchivePath = "app-1.8.1.6/Payload.dll",
                Size = size,
                CompressedSize = compressedSize,
                CompressionMethod = method,
                DataOffset = dataOffset,
                Sha256 = ComputeSha256(content)
            };

            VersionedUpdateManager.DownloadArchiveEntryAsync(
                client,
                "https://example.test/package.zip",
                manifestFile,
                destination,
                _ => { },
                CancellationToken.None).GetAwaiter().GetResult();

            Check(File.ReadAllBytes(destination).SequenceEqual(content), "decompressed bytes must match");
            AssertEqual(
                $"bytes={dataOffset}-{dataOffset + compressedSize - 1}",
                handler.LastRangeHeader,
                "updater must request only the ZIP entry byte range");
        }

        private static void PreparedInstallAndStateFilesRoundTrip()
        {
            string root = CreateCaseDirectory("state");
            string dataRoot = Path.Combine(root, "data");
            string previousRoot = App.RootPath;
            string previousInstallRoot = App.InstallRootPath;
            try
            {
                App.InstallRootPath = root;
                App.RootPath = dataRoot;
                string version = "1.8.1.6";
                string appDirectory = WriteCompleteFakeAppDirectory(root, version);
                string entryPoint = AppPaths.GetVersionedEntryPoint(root, version);

                var pending = new VersionedPendingTransaction
                {
                    TargetVersion = version,
                    TargetPath = VersionedLayoutStore.NormalizeActiveRelativePath(version),
                    LauncherSha256 = new string('a', 64)
                };
                VersionedLayoutStore.WritePending(dataRoot, pending);
                AssertEqual(true, VersionedUpdateManager.IsPreparedInstall(version), "prepared install detected");

                var state = new VersionedInstallState
                {
                    ActiveVersion = version,
                    ActivePath = VersionedLayoutStore.NormalizeActiveRelativePath(version),
                    PreviousVersion = "1.8.1.5"
                };
                VersionedLayoutStore.WriteState(dataRoot, state);
                var readState = VersionedLayoutStore.ReadState(dataRoot);
                AssertEqual(version, readState.ActiveVersion, "state version roundtrip");
                AssertEqual("1.8.1.5", readState.PreviousVersion, "previous state version roundtrip");

                File.Delete(Path.Combine(appDirectory, "InkCanvasForClass.runtimeconfig.json"));
                AssertEqual(false, VersionedUpdateManager.IsPreparedInstall(version), "incomplete app is not prepared");
            }
            finally
            {
                App.RootPath = previousRoot;
                App.InstallRootPath = previousInstallRoot;
            }
        }

        private static void StageVersionOnlyRequestsChangedArchiveEntries()
        {
            string root = CreateCaseDirectory("stage");
            string dataRoot = Path.Combine(root, "data");
            string previousRoot = App.RootPath;
            string previousInstallRoot = App.InstallRootPath;
            try
            {
                App.InstallRootPath = root;
                App.RootPath = dataRoot;
                const string version = "1.8.1.7-beta2";
                string currentRuntime = Path.Combine(root, "app-1.8.1.5");
                Directory.CreateDirectory(currentRuntime);

                byte[] launcherData = System.Text.Encoding.UTF8.GetBytes("launcher-v2");
                byte[] stableData = System.Text.Encoding.UTF8.GetBytes("stable-same");
                byte[] changedData = System.Text.Encoding.UTF8.GetBytes("changed-new");
                byte[] entryData = System.Text.Encoding.UTF8.GetBytes("entry-new");
                byte[] libraryData = System.Text.Encoding.UTF8.GetBytes("library-same");
                byte[] runtimeConfigData = System.Text.Encoding.UTF8.GetBytes("{\"runtimeOptions\":{}}");
                byte[] depsData = System.Text.Encoding.UTF8.GetBytes("{\"runtimeTarget\":{}}");

                File.WriteAllBytes(AppPaths.GetLauncherPath(root), launcherData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "Stable.dll"), stableData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "Changed.dll"), System.Text.Encoding.UTF8.GetBytes("changed-old"));
                File.WriteAllBytes(Path.Combine(currentRuntime, "InkCanvasForClass.dll"), libraryData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "InkCanvasForClass.runtimeconfig.json"), runtimeConfigData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "InkCanvasForClass.deps.json"), depsData);

                string zipPath = Path.Combine(root, "full-package.zip");
                var archiveFiles = new Dictionary<string, byte[]>
                {
                    ["InkCanvasForClass.exe"] = launcherData,
                    [$"app-{version}/InkCanvasForClass.exe"] = entryData,
                    [$"app-{version}/InkCanvasForClass.dll"] = libraryData,
                    [$"app-{version}/InkCanvasForClass.runtimeconfig.json"] = runtimeConfigData,
                    [$"app-{version}/InkCanvasForClass.deps.json"] = depsData,
                    [$"app-{version}/Stable.dll"] = stableData,
                    [$"app-{version}/Changed.dll"] = changedData
                };
                using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (var pair in archiveFiles.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        var entry = zip.CreateEntry(pair.Key, CompressionLevel.Optimal);
                        using var output = entry.Open();
                        output.Write(pair.Value, 0, pair.Value.Length);
                    }
                }

                byte[] zipBytes = File.ReadAllBytes(zipPath);
                var zipEntries = ReadZipEntries(zipBytes);
                var manifest = new VersionedUpdateManifest
                {
                    SchemaVersion = 1,
                    Version = version,
                    Branch = "net10",
                    Architecture = "x64",
                    Runtime = "self-contained",
                    PackageName = Path.GetFileName(zipPath),
                    PackageSha256 = ComputeSha256(zipBytes),
                    EntryPoint = $"app-{version}/InkCanvasForClass.exe",
                    Launcher = "InkCanvasForClass.exe"
                };
                manifest.Files.Add(BuildManifestFile("InkCanvasForClass.exe", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.exe", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.dll", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.runtimeconfig.json", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.deps.json", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/Stable.dll", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/Changed.dll", archiveFiles, zipEntries));

                var handler = new RangeResponseHandler(zipBytes);
                using var client = new HttpClient(handler);
                bool staged = VersionedUpdateManager.StageVersionAsync(
                    root,
                    dataRoot,
                    version,
                    manifest,
                    client,
                    "https://example.test/full-package.zip",
                    null,
                    CancellationToken.None,
                    currentRuntime).GetAwaiter().GetResult();

                AssertEqual(true, staged, "staging should succeed");
                AssertEqual(2, handler.Ranges.Count, "only entry assembly and changed DLL should be fetched");
                Check(
                    changedData.SequenceEqual(File.ReadAllBytes(Path.Combine(root, $"app-{version}", "Changed.dll"))),
                    "changed DLL staged");
                Check(
                    stableData.SequenceEqual(File.ReadAllBytes(Path.Combine(root, $"app-{version}", "Stable.dll"))),
                    "unchanged DLL reused locally");
                AssertEqual(true, VersionedUpdateManager.IsPreparedInstall(version), "staged version is ready to install");
            }
            finally
            {
                App.RootPath = previousRoot;
                App.InstallRootPath = previousInstallRoot;
            }
        }

        private static void StageVersionReusesAnAlreadyInstalledTargetWithoutDownload()
        {
            string root = CreateCaseDirectory("stage-existing");
            string dataRoot = Path.Combine(root, "data");
            string previousRoot = App.RootPath;
            string previousInstallRoot = App.InstallRootPath;
            try
            {
                App.InstallRootPath = root;
                App.RootPath = dataRoot;
                const string version = "1.8.1.6";
                string currentRuntime = Path.Combine(root, "app-1.8.1.5");
                Directory.CreateDirectory(currentRuntime);
                string launcherPath = AppPaths.GetLauncherPath(root);
                string targetEntryPoint = AppPaths.GetVersionedEntryPoint(root, version);
                string targetLibraryPath = Path.Combine(
                    AppPaths.GetVersionedAppDirectory(root, version),
                    "Lib.dll");
                string targetManagedDllPath = Path.Combine(
                    AppPaths.GetVersionedAppDirectory(root, version),
                    "InkCanvasForClass.dll");
                string targetRuntimeConfigPath = Path.Combine(
                    AppPaths.GetVersionedAppDirectory(root, version),
                    "InkCanvasForClass.runtimeconfig.json");
                string targetDepsJsonPath = Path.Combine(
                    AppPaths.GetVersionedAppDirectory(root, version),
                    "InkCanvasForClass.deps.json");
                WriteTestFile(launcherPath, "launcher-same");
                WriteTestFile(targetEntryPoint, "entry-same");
                WriteTestFile(targetLibraryPath, "library-same");
                WriteTestFile(targetManagedDllPath, "library-core-same");
                WriteTestFile(targetRuntimeConfigPath, "{}");
                WriteTestFile(targetDepsJsonPath, "{}");

                var manifest = new VersionedUpdateManifest
                {
                    SchemaVersion = 1,
                    Version = version,
                    Branch = "net10",
                    Architecture = "x64",
                    Runtime = "framework-dependent",
                    PackageName = $"InkCanvasForClass.CE.{version}-x64-net10.zip",
                    PackageSha256 = ComputeSha256(Array.Empty<byte>()),
                    EntryPoint = $"app-{version}/InkCanvasForClass.exe",
                    Launcher = "InkCanvasForClass.exe"
                };
                manifest.Files.Add(CreateFile(
                    "InkCanvasForClass.exe",
                    "InkCanvasForClass.exe",
                    launcherPath));
                manifest.Files.Add(CreateFile(
                    $"app-{version}/InkCanvasForClass.exe",
                    $"app-{version}/InkCanvasForClass.exe",
                    targetEntryPoint));
                manifest.Files.Add(CreateFile(
                    $"app-{version}/Lib.dll",
                    $"app-{version}/Lib.dll",
                    targetLibraryPath));
                manifest.Files.Add(CreateFile(
                    $"app-{version}/InkCanvasForClass.dll",
                    $"app-{version}/InkCanvasForClass.dll",
                    targetManagedDllPath));
                manifest.Files.Add(CreateFile(
                    $"app-{version}/InkCanvasForClass.runtimeconfig.json",
                    $"app-{version}/InkCanvasForClass.runtimeconfig.json",
                    targetRuntimeConfigPath));
                manifest.Files.Add(CreateFile(
                    $"app-{version}/InkCanvasForClass.deps.json",
                    $"app-{version}/InkCanvasForClass.deps.json",
                    targetDepsJsonPath));

                var handler = new FailingHttpHandler();
                using var client = new HttpClient(handler);
                bool staged = VersionedUpdateManager.StageVersionAsync(
                    root,
                    dataRoot,
                    version,
                    manifest,
                    client,
                    "https://example.test/full-package.zip",
                    null,
                    CancellationToken.None,
                    currentRuntime).GetAwaiter().GetResult();

                AssertEqual(true, staged, "existing installed target should stage without network");
                AssertEqual(0, handler.RequestCount,
                    "already installed target with matching hashes must not download any file");
                AssertEqual("library-same", File.ReadAllText(targetLibraryPath),
                    "existing target file should remain intact");
                AssertEqual(true, VersionedUpdateManager.IsPreparedInstall(version),
                    "already installed target should be prepared for local activation");
            }
            finally
            {
                App.RootPath = previousRoot;
                App.InstallRootPath = previousInstallRoot;
            }
        }

        private static void StageVersionAndLayoutUpdateSupportsInPlaceSameVersionRepair()
        {
            string root = Path.Combine(
                App.InstallRootPath,
                "rp-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
            string dataRoot = Path.Combine(root, "data");
            string previousRoot = App.RootPath;
            string previousInstallRoot = App.InstallRootPath;
            try
            {
                App.InstallRootPath = root;
                App.RootPath = dataRoot;
                const string version = "1.8.1.5";
                string currentRuntime = AppPaths.GetVersionedAppDirectory(root, version);
                Directory.CreateDirectory(currentRuntime);

                string harmlessExecutable = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "where.exe");
                byte[] launcherData = File.ReadAllBytes(harmlessExecutable);
                byte[] entryData = File.ReadAllBytes(harmlessExecutable);
                byte[] goodDllData = Encoding.UTF8.GetBytes("repaired-good-dll");
                byte[] corruptedDllData = Encoding.UTF8.GetBytes("corrupted-old-dll");
                byte[] libraryData = Encoding.UTF8.GetBytes("library-same");
                byte[] runtimeConfigData = Encoding.UTF8.GetBytes("{\"runtimeOptions\":{}}");
                byte[] depsData = Encoding.UTF8.GetBytes("{\"runtimeTarget\":{}}");

                File.WriteAllBytes(AppPaths.GetLauncherPath(root), launcherData);
                File.WriteAllBytes(Path.Combine(currentRuntime, AppPaths.LauncherFileName), entryData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "Corrupted.dll"), corruptedDllData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "InkCanvasForClass.dll"), libraryData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "InkCanvasForClass.runtimeconfig.json"), runtimeConfigData);
                File.WriteAllBytes(Path.Combine(currentRuntime, "InkCanvasForClass.deps.json"), depsData);

                string zipPath = Path.Combine(root, "repair-package.zip");
                var archiveFiles = new Dictionary<string, byte[]>
                {
                    ["InkCanvasForClass.exe"] = launcherData,
                    [$"app-{version}/InkCanvasForClass.exe"] = entryData,
                    [$"app-{version}/InkCanvasForClass.dll"] = libraryData,
                    [$"app-{version}/InkCanvasForClass.runtimeconfig.json"] = runtimeConfigData,
                    [$"app-{version}/InkCanvasForClass.deps.json"] = depsData,
                    [$"app-{version}/Corrupted.dll"] = goodDllData
                };
                using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
                {
                    foreach (var pair in archiveFiles.OrderBy(p => p.Key, StringComparer.Ordinal))
                    {
                        var entry = zip.CreateEntry(pair.Key, CompressionLevel.Optimal);
                        using var output = entry.Open();
                        output.Write(pair.Value, 0, pair.Value.Length);
                    }
                }

                byte[] zipBytes = File.ReadAllBytes(zipPath);
                var zipEntries = ReadZipEntries(zipBytes);
                var manifest = new VersionedUpdateManifest
                {
                    SchemaVersion = 1,
                    Version = version,
                    Branch = "net10",
                    Architecture = "x64",
                    Runtime = "framework-dependent",
                    PackageName = Path.GetFileName(zipPath),
                    PackageSha256 = ComputeSha256(zipBytes),
                    EntryPoint = $"app-{version}/InkCanvasForClass.exe",
                    Launcher = "InkCanvasForClass.exe"
                };
                manifest.Files.Add(BuildManifestFile("InkCanvasForClass.exe", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.exe", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.dll", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.runtimeconfig.json", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/InkCanvasForClass.deps.json", archiveFiles, zipEntries));
                manifest.Files.Add(BuildManifestFile($"app-{version}/Corrupted.dll", archiveFiles, zipEntries));

                var handler = new RangeResponseHandler(zipBytes);
                using var client = new HttpClient(handler);
                bool staged = VersionedUpdateManager.StageVersionAsync(
                    root,
                    dataRoot,
                    version,
                    manifest,
                    client,
                    "https://example.test/repair-package.zip",
                    null,
                    CancellationToken.None,
                    currentRuntime).GetAwaiter().GetResult();

                AssertEqual(true, staged, "same-version repair should stage into payload without throwing");
                AssertEqual(1, handler.Ranges.Count, "only the corrupted file should be downloaded");
                VersionedPendingTransaction pending = VersionedLayoutStore.ReadPending(dataRoot);
                Check(!string.IsNullOrWhiteSpace(pending?.AppCandidatePath),
                    "same-version repair must record AppCandidatePath in pending transaction");
                AssertEqual(true, VersionedUpdateManager.IsPreparedInstall(version),
                    "same-version repair candidate should be recognized as prepared install");
                Check(corruptedDllData.SequenceEqual(File.ReadAllBytes(Path.Combine(currentRuntime, "Corrupted.dll"))),
                    "live running version directory must remain untouched before handoff");

                bool handled = VersionedUpdateManager.TryHandleLayoutUpdateCommand(
                    new[]
                    {
                        "--layout-update-mode",
                        $"--layout-root={root}",
                        $"{AppPaths.DataRootArgumentPrefix}{dataRoot}",
                        $"--target-version={version}",
                        "--old-process-id=-1",
                        "--is-silence=true"
                    },
                    out int exitCode);
                AssertEqual(true, handled, "same-version repair layout command handled");
                AssertEqual(0, exitCode, "same-version repair layout command exit code");
                Check(goodDllData.SequenceEqual(File.ReadAllBytes(Path.Combine(currentRuntime, "Corrupted.dll"))),
                    "corrupted file in app-<version> must be replaced after layout handoff");
                AssertEqual(null, VersionedLayoutStore.ReadPending(dataRoot),
                    "pending transaction consumed after same-version repair");
                Thread.Sleep(500);
            }
            finally
            {
                App.RootPath = previousRoot;
                App.InstallRootPath = previousInstallRoot;
            }
        }

        private static void DownloadArchiveEntryRetriesTransientRangeFailure()
        {
            string root = CreateCaseDirectory("range-retry");
            string zipPath = Path.Combine(root, "retry.zip");
            string destination = Path.Combine(root, "out", "Retry.dll");
            byte[] content = Encoding.UTF8.GetBytes("retry-range-payload-" + new string('z', 4096));

            using (var stream = new FileStream(zipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("app-1.8.1.6/Retry.dll", CompressionLevel.Optimal);
                using var output = entry.Open();
                output.Write(content, 0, content.Length);
            }

            byte[] zipBytes = File.ReadAllBytes(zipPath);
            var zipEntries = ReadZipEntries(zipBytes);
            var slice = zipEntries["app-1.8.1.6/Retry.dll"];
            var manifestFile = new VersionedUpdateFile
            {
                ArchivePath = "app-1.8.1.6/Retry.dll",
                Size = content.Length,
                CompressedSize = slice.CompressedSize,
                CompressionMethod = slice.CompressionMethod,
                DataOffset = slice.DataOffset,
                Sha256 = ComputeSha256(content)
            };

            var handler = new FlakyOnceRangeHandler(zipBytes);
            using var client = new HttpClient(handler);
            VersionedUpdateManager.DownloadArchiveEntryAsync(
                client,
                "https://example.test/retry.zip",
                manifestFile,
                destination,
                _ => { },
                CancellationToken.None).GetAwaiter().GetResult();

            AssertEqual(2, handler.AttemptCount, "transient 503 should be retried once");
            Check(content.SequenceEqual(File.ReadAllBytes(destination)),
                "retried download content must match");
        }

        private static void ProcessProtectionExcludesVersionedUpdateDirectory()
        {
            string updateFile = Path.Combine(App.RootPath, "Update", "payload", "1.8.1.6", "launcher.exe");
            AssertEqual(true, ProcessProtectionManager.IsExcludedPath(updateFile),
                "ProcessProtectionManager must exclude data/Update from locking");
        }

        private static void ManifestUrlDerivesFromPackageAsset()
        {
            AssertEqual(
                "https://example.test/InkCanvasForClass.CE.1.8.1.6-x64-net10.manifest.json",
                AutoUpdateHelper.BuildManifestUrlFromPackageUrl(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.6-x64-net10.zip?download=1"),
                "manifest asset URL");
            AssertEqual(
                "https://example.test/InkCanvasForClass.CE.1.8.1.6.manifest.json",
                AutoUpdateHelper.BuildUnifiedManifestUrlFromPackageUrl(
                    "https://example.test/InkCanvasForClass.CE.1.8.1.6-x64-net10.zip?download=1",
                    "v1.8.1.6"),
                "unified manifest asset URL");
            AssertEqual(
                null,
                AutoUpdateHelper.BuildManifestUrlFromPackageUrl("https://example.test/download/123"),
                "non-zip URL has no manifest candidate");
        }

        private static void UnifiedManifestSelectsMatchingPackage()
        {
            var x64 = CreateValidManifest("1.8.1.6");
            x64.Architecture = "x64";
            x64.Runtime = "framework-dependent";
            x64.PackageName = "InkCanvasForClass.CE.1.8.1.6-x64-net10.zip";

            var x64Portable = CreateValidManifest("1.8.1.6");
            x64Portable.Architecture = "x64";
            x64Portable.Runtime = "framework-dependent";
            x64Portable.PackageName = "InkCanvasForClass.CE.1.8.1.6-x64-portable-net10.zip";

            var arm64 = CreateValidManifest("1.8.1.6");
            arm64.Architecture = "arm64";
            arm64.Runtime = "framework-dependent";
            arm64.PackageName = "InkCanvasForClass.CE.1.8.1.6-arm64-net10.zip";

            var release = new VersionedReleaseManifest
            {
                SchemaVersion = 2,
                Version = "1.8.1.6",
                Packages = new List<VersionedUpdateManifest> { x64Portable, x64, arm64 }
            };

            AssertEqual(
                x64.PackageName,
                release.SelectPackage(
                    "1.8.1.6",
                    "net10",
                    "x64",
                    "framework-dependent",
                    x64.PackageName)?.PackageName,
                "unified manifest selects the exact package name");
            AssertEqual(
                x64Portable.PackageName,
                release.SelectPackage(
                    "1.8.1.6",
                    "net10",
                    "x64",
                    "framework-dependent",
                    x64Portable.PackageName)?.PackageName,
                "unified manifest can select the portable package by name");
            AssertEqual(
                x64.PackageName,
                release.SelectPackage(
                    "1.8.1.6",
                    "net10",
                    "x64",
                    "framework-dependent",
                    null)?.PackageName,
                "unified manifest fallback prefers the normal update package");
            AssertEqual(
                null,
                release.SelectPackage(
                    "1.8.1.6",
                    "net10",
                    "x64",
                    "framework-dependent",
                    "missing-package.zip"),
                "unified manifest does not guess when the exact package name is absent");

            string json = JsonConvert.SerializeObject(release);
            var roundTrip = JsonConvert.DeserializeObject<VersionedReleaseManifest>(json);
            AssertEqual(
                arm64.PackageName,
                roundTrip.SelectPackage(
                    "1.8.1.6",
                    "net10",
                    "arm64",
                    "framework-dependent",
                    arm64.PackageName)?.PackageName,
                "unified manifest round-trips through JSON");
        }

        private static void UnifiedManifestFetchesMatchingPackage()
        {
            var previousSettings = SettingsManager.Settings;
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                var settings = new Settings();
                settings.Startup.UpdatePackageDotNetVersion = UpdatePackageDotNetVersion.Net10;
                settings.Startup.UpdatePackageArchitecture = UpdatePackageArchitecture.X64;
                settings.Startup.UpdatePackageRuntime = UpdatePackageRuntime.FrameworkDependent;
                SettingsManager.Settings = settings;

                var package = CreateValidManifest("9.9.9.9");
                package.Branch = "net10";
                package.Architecture = "x64";
                package.Runtime = "framework-dependent";
                package.PackageName = "renamed-x64-package.zip";
                var release = new VersionedReleaseManifest
                {
                    SchemaVersion = 2,
                    Version = "9.9.9.9",
                    Packages = new List<VersionedUpdateManifest> { package }
                };
                string json = JsonConvert.SerializeObject(release);

                listener.Start();
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Task serverTask = Task.Run(() =>
                {
                    using TcpClient client = listener.AcceptTcpClient();
                    using NetworkStream stream = client.GetStream();
                    var requestBuffer = new byte[4096];
                    int read;
                    var request = new MemoryStream();
                    while ((read = stream.Read(requestBuffer, 0, requestBuffer.Length)) > 0)
                    {
                        request.Write(requestBuffer, 0, read);
                        string text = Encoding.ASCII.GetString(request.ToArray());
                        if (text.Contains("\r\n\r\n")) break;
                    }

                    byte[] body = Encoding.UTF8.GetBytes(json);
                    byte[] headers = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 200 OK\r\n" +
                        "Content-Type: application/json\r\n" +
                        $"Content-Length: {body.Length}\r\n" +
                        "Connection: close\r\n\r\n");
                    stream.Write(headers, 0, headers.Length);
                    stream.Write(body, 0, body.Length);
                });

                VersionedUpdateManifest fetched = VersionedUpdateManager.TryFetchReleasePackageAsync(
                    "9.9.9.9",
                    $"http://127.0.0.1:{port}/InkCanvasForClass.CE.9.9.9.9.manifest.json",
                    CancellationToken.None).GetAwaiter().GetResult();
                AssertEqual(
                    "renamed-x64-package.zip",
                    fetched?.PackageName,
                    "unified manifest HTTP fetch resolves the mapped package");
                serverTask.GetAwaiter().GetResult();
            }
            finally
            {
                listener.Stop();
                SettingsManager.Settings = previousSettings;
            }
        }

        private static void VersionFormatterFormatsModernAndLegacyMetadata()
        {
            AssertEqual(
                "1.8.1.10-preview2 (cedd5cc)",
                AppVersionFormatter.FormatInformationalVersion(
                    "1.8.1.10-preview2+cedd5cc9730856ce9224473bed519f4f6b571cce"),
                "modern preview metadata");
            AssertEqual(
                "1.8.1.8 (abcdef0)",
                AppVersionFormatter.FormatInformationalVersion(
                    "1.8.1.8+abcdef0123456789"),
                "stable metadata uses seven-character commit");
            AssertEqual(
                "1.8.1.6 (abcdef0)",
                AppVersionFormatter.FormatInformationalVersion(
                    "1.8.1.6.abcdef0",
                    new Version(1, 8, 1, 6)),
                "legacy net6 metadata");
            AssertEqual(
                "1.8.1.8",
                AppVersionFormatter.FormatInformationalVersion("1.8.1.8"),
                "metadata without commit");
            AssertEqual(
                "1.8.1.6",
                AppVersionFormatter.GetReleaseTag("1.8.1.6.abcdef0", new Version(1, 8, 1, 6)),
                "legacy release tag extraction");
            AssertEqual(
                "abcdef0",
                AppVersionFormatter.GetCommit("1.8.1.6.abcdef0"),
                "legacy commit extraction");
        }

        private static void TelemetryVersionPreservesPrereleaseChannel()
        {
            AssertEqual(
                "1.8.1.13-preview1",
                TelemetryUploader.ResolveTelemetryVersion(
                    "1.8.1.13-preview1",
                    "1.8.1.13+abcdef0",
                    new Version(1, 8, 1, 13)),
                "telemetry must keep the full release tag from the active versioned layout");
            AssertEqual(
                "1.8.1.13-preview1",
                TelemetryUploader.ResolveTelemetryVersion(
                    "UNKNOWN",
                    "1.8.1.13-preview1+abcdef0",
                    new Version(1, 8, 1, 13)),
                "telemetry fallback must keep the prerelease suffix from informational version");
            AssertEqual(
                "1.8.1.12",
                TelemetryUploader.ResolveTelemetryVersion(
                    null,
                    "1.8.1.12+abcdef0",
                    new Version(1, 8, 1, 12)),
                "stable telemetry fallback must use the release tag");
            AssertEqual(
                "1.8.1.9",
                TelemetryUploader.ResolveTelemetryVersion(
                    "v1.8.1.9",
                    null,
                    new Version(1, 8, 1, 9)),
                "telemetry version must normalize a leading v prefix");
        }

        private static void AboutPageDisplaysAssemblyVersionWithCommit()
        {
            var page = new AboutPage();
            MethodInfo loadSettings = typeof(AboutPage).GetMethod(
                "LoadSettings",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Check(loadSettings != null, "AboutPage.LoadSettings must exist");
            loadSettings.Invoke(page, null);

            FieldInfo versionField = typeof(AboutPage).GetField(
                "AppVersionTextBlock",
                BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);
            var versionText = versionField?.GetValue(page) as TextBlock;
            Check(versionText != null, "AboutPage version text block must exist");

            string expected = AppVersionFormatter.FormatAssembly(typeof(AboutPage).Assembly);
            AssertEqual(expected, versionText.Text, "About page uses the shared version formatter");
            Check(
                AppVersionFormatter.TryReadFileMetadata(
                    typeof(AboutPage).Assembly.Location,
                    out _,
                    out _,
                    out string commit),
                "test app assembly must expose commit metadata");
            Check(
                versionText.Text.Contains("(" + commit + ")"),
                "About page must display the built commit hash");
        }

        private static void UpdatePayloadValidationRejectsIncompletePackages()
        {
            string root = CreateCaseDirectory("payload-validation");
            string transportRoot = Path.Combine(root, "transport");
            string bootstrapApp = Path.Combine(
                transportRoot,
                "runtimes",
                "_icc_bootstrap",
                "app-1.8.1.10-preview3");
            WriteTestFile(Path.Combine(transportRoot, "InkCanvasForClass.exe"), "launcher");
            WriteTestFile(Path.Combine(bootstrapApp, "InkCanvasForClass.exe"), "app");
            WriteTestFile(Path.Combine(bootstrapApp, "InkCanvasForClass.dll"), "dll");

            AssertEqual(
                false,
                AutoUpdateHelper.TryValidateUpdatePayload(
                    transportRoot,
                    "1.8.1.10-preview3",
                    out string error),
                "transport package with missing runtime files must be rejected");
            Check(error.Contains("runtimeconfig"), "incomplete package error should describe missing file");

            WriteTestFile(Path.Combine(bootstrapApp, "InkCanvasForClass.runtimeconfig.json"), "{}");
            WriteTestFile(Path.Combine(bootstrapApp, "InkCanvasForClass.deps.json"), "{}");
            AssertEqual(
                true,
                AutoUpdateHelper.TryValidateUpdatePayload(
                    transportRoot,
                    "1.8.1.10-preview3",
                    out _),
                "complete transport package is accepted");

            string flatRoot = Path.Combine(root, "flat");
            WriteTestFile(Path.Combine(flatRoot, "InkCanvasForClass.exe"), "single-file-app");
            AssertEqual(
                true,
                AutoUpdateHelper.TryValidateUpdatePayload(flatRoot, "1.8.1.6", out _),
                "self-contained single-file legacy package remains accepted");
        }

        private static void InstalledVersionsIgnoreIncompleteAndMismatchedDirectories()
        {
            string root = CreateCaseDirectory("installed-invalid");
            string dataRoot = Path.Combine(root, "data");
            string realAppAssembly = typeof(Ink_Canvas.App).Assembly.Location;
            Check(
                AppVersionFormatter.TryReadFileMetadata(
                    realAppAssembly,
                    out string realVersionTag,
                    out string realDisplayVersion,
                    out string realCommit),
                "test app assembly must expose release metadata");

            string matching = WriteCompleteFakeAppDirectory(root, realVersionTag);
            File.Copy(
                realAppAssembly,
                Path.Combine(matching, "InkCanvasForClass.dll"),
                overwrite: true);

            string incomplete = AppPaths.GetVersionedAppDirectory(root, "1.8.1.10-preview1");
            WriteTestFile(Path.Combine(incomplete, "InkCanvasForClass.exe"), "host");
            WriteTestFile(Path.Combine(incomplete, "InkCanvasForClass.dll"), "dll");

            string mismatched = WriteCompleteFakeAppDirectory(root, "9.9.9.9");
            File.Copy(
                realAppAssembly,
                Path.Combine(mismatched, "InkCanvasForClass.dll"),
                overwrite: true);

            IReadOnlyList<InstalledAppVersion> installed =
                InstalledVersionManager.ListInstalledVersions(root, dataRoot);
            AssertEqual(
                realVersionTag,
                string.Join(",", installed.Select(item => item.Version)),
                "incomplete and metadata-mismatched directories are hidden from local versions");
            AssertEqual(
                realDisplayVersion,
                installed.Single().DisplayVersion,
                "matching version directory displays real assembly version and commit");
            AssertEqual(
                realCommit,
                installed.Single().CommitHash,
                "matching version directory exposes commit hash");
            AssertEqual(
                false,
                InstalledVersionManager.TryPrepareInstalledVersionSwitch(
                    "1.8.1.10-preview1",
                    out string switchError),
                "incomplete local version cannot be activated");
            Check(switchError.Contains("不可用"), "rejected local switch should explain invalid directory");
        }

        private static void UpdateInstallGateRejectsConcurrentOwners()
        {
            string root = CreateCaseDirectory("install-gate");
            using UpdateInstallGate first = UpdateInstallGate.TryAcquire(root, TimeSpan.Zero);
            Check(first != null, "first update gate owner should acquire lock");
            using (UpdateInstallGate second = UpdateInstallGate.TryAcquire(
                       root,
                       TimeSpan.FromMilliseconds(50)))
            {
                Check(second == null, "concurrent update gate owner must be rejected");
            }

            first.Dispose();
            using UpdateInstallGate third = UpdateInstallGate.TryAcquire(root, TimeSpan.Zero);
            Check(third != null, "released update gate should be acquirable");
        }

        private static void RetainedOldVersionsSettingIsClamped()
        {
            var startup = new Startup();
            AssertEqual(3, startup.MaxRetainedOldVersions, "default retained old version count");
            startup.MaxRetainedOldVersions = -5;
            AssertEqual(0, startup.MaxRetainedOldVersions, "negative retained old version count clamped");
            startup.MaxRetainedOldVersions = 999;
            AssertEqual(10, startup.MaxRetainedOldVersions, "large retained old version count clamped");
            startup.MaxRetainedOldVersions = 7;
            AssertEqual(7, startup.MaxRetainedOldVersions, "valid retained old version count kept");
            AssertEqual(
                3,
                JsonConvert.DeserializeObject<Startup>("{}").MaxRetainedOldVersions,
                "missing retained old version setting uses default");
            AssertEqual(
                6,
                JsonConvert.DeserializeObject<Startup>("{\"maxRetainedOldVersions\":6}").MaxRetainedOldVersions,
                "retained old version setting round-trips through JSON");
        }

        private static void InstalledVersionsListAndCleanupRespectRetentionAndProtection()
        {
            string root = CreateCaseDirectory("installed-cleanup");
            string dataRoot = Path.Combine(root, "data");
            string runtimeDirectory = Path.Combine(root, "app-1.8.1.10");

            foreach (string version in new[]
                     {
                         "1.8.1.2", "1.8.1.3", "1.8.1.4",
                         "1.8.1.10", "1.8.1.11", "1.8.1.12"
                     })
            {
                WriteCompleteFakeAppDirectory(
                    root,
                    version,
                    version + "-" + new string('x', 1024));
            }

            WriteTestFile(Path.Combine(root, "app-broken", "readme.txt"), "keep-broken");
            WriteTestFile(Path.Combine(root, "not-an-app", "file.txt"), "keep-unrelated");
            WriteTestFile(Path.Combine(root, "runtime", "x64", "hostfxr.dll"), "keep-runtime");
            WriteTestFile(AppPaths.GetLauncherPath(root), "launcher");
            WriteTestFile(Path.Combine(dataRoot, "Configs", "Settings.json"), "settings");

            VersionedLayoutStore.WriteState(dataRoot, new VersionedInstallState
            {
                ActiveVersion = "1.8.1.11",
                ActivePath = VersionedLayoutStore.NormalizeActiveRelativePath("1.8.1.11")
            });
            VersionedLayoutStore.WritePending(dataRoot, new VersionedPendingTransaction
            {
                TargetVersion = "1.8.1.2",
                TargetPath = VersionedLayoutStore.NormalizeActiveRelativePath("1.8.1.2")
            });

            var installed = InstalledVersionManager.ListInstalledVersions(root, dataRoot, runtimeDirectory);
            AssertEqual(
                "1.8.1.12,1.8.1.11,1.8.1.10,1.8.1.4,1.8.1.3,1.8.1.2",
                string.Join(",", installed.Select(version => version.Version)),
                "installed versions sort numerically");
            AssertEqual(
                true,
                installed.Single(version => version.Version == "1.8.1.10").IsCurrentProcess,
                "current runtime version marked");
            AssertEqual(
                true,
                installed.Single(version => version.Version == "1.8.1.10").IsActive,
                "current runtime version is treated as active");
            AssertEqual(
                true,
                installed.Single(version => version.Version == "1.8.1.2").IsPendingTarget,
                "pending target marked");

            var plan = InstalledVersionManager.PlanCleanupOldVersions(
                root,
                dataRoot,
                1,
                runtimeDirectory);
            AssertEqual(
                "1.8.1.4,1.8.1.3",
                string.Join(",", plan.VersionsToDelete.Select(version => version.Version)),
                "only numeric-oldest unprotected versions are planned for deletion");
            AssertEqual(
                "1.8.1.12,1.8.1.11,1.8.1.10,1.8.1.2",
                string.Join(",", plan.VersionsToKeep.Select(version => version.Version)),
                "active, state active, pending target and newest retained old version are kept");

            var result = InstalledVersionManager.CleanupOldVersions(
                root,
                dataRoot,
                1,
                runtimeDirectory);
            AssertEqual(2, result.DeletedVersions.Count, "cleanup deletes two outdated versions");
            AssertEqual(0, result.FailedVersions.Count, "cleanup has no failures");
            AssertEqual(plan.ReclaimableBytes, result.FreedBytes, "cleanup reports reclaimed bytes");

            Check(!Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.4")),
                "oldest protected-range version should be removed");
            Check(!Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.3")),
                "second outdated version should be removed");
            Check(Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.12")),
                "newest retained old version should remain");
            Check(Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.11")),
                "state active version should remain");
            Check(Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.10")),
                "current runtime version should remain");
            Check(Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.2")),
                "pending target should remain");
            Check(Directory.Exists(Path.Combine(root, "app-broken")),
                "broken app directory without entry point should not be deleted");
            Check(Directory.Exists(Path.Combine(root, "not-an-app")),
                "unrelated directory should not be deleted");
            Check(File.Exists(Path.Combine(root, "runtime", "x64", "hostfxr.dll")),
                "runtime directory should not be touched");
            Check(File.Exists(Path.Combine(dataRoot, "Configs", "Settings.json")),
                "persistent data should not be touched");
            Check(File.Exists(AppPaths.GetLauncherPath(root)),
                "root launcher should not be touched");
        }

        private static void InstalledVersionCleanupKeepZeroStillProtectsActiveAndPending()
        {
            string root = CreateCaseDirectory("installed-cleanup-zero");
            string dataRoot = Path.Combine(root, "data");
            foreach (string version in new[] { "1.8.1.2", "1.8.1.3", "1.8.1.4" })
            {
                WriteCompleteFakeAppDirectory(root, version);
            }

            VersionedLayoutStore.WriteState(dataRoot, new VersionedInstallState
            {
                ActiveVersion = "1.8.1.4",
                ActivePath = VersionedLayoutStore.NormalizeActiveRelativePath("1.8.1.4")
            });
            VersionedLayoutStore.WritePending(dataRoot, new VersionedPendingTransaction
            {
                TargetVersion = "1.8.1.3",
                TargetPath = VersionedLayoutStore.NormalizeActiveRelativePath("1.8.1.3")
            });

            var result = InstalledVersionManager.CleanupOldVersions(
                root,
                dataRoot,
                0,
                Path.Combine(root, "app-1.8.1.4"));
            AssertEqual(
                "1.8.1.2",
                string.Join(",", result.DeletedVersions),
                "keep-zero deletes only non-protected old version");
            Check(Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.4")),
                "active version survives keep-zero cleanup");
            Check(Directory.Exists(AppPaths.GetVersionedAppDirectory(root, "1.8.1.3")),
                "pending target survives keep-zero cleanup");
        }

        private static void InstalledVersionSwitchPreparesTransactionWithoutDownload()
        {
            string root = Path.Combine(
                App.InstallRootPath,
                "iv-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
            string dataRoot = Path.Combine(root, "data");
            string previousRoot = App.RootPath;
            string previousInstallRoot = App.InstallRootPath;
            try
            {
                App.InstallRootPath = root;
                App.RootPath = dataRoot;

                string currentRuntime = WriteCompleteFakeAppDirectory(root, "1.8.1.3");
                WriteCompleteFakeAppDirectory(root, "1.8.1.2");
                string targetEntryPoint = AppPaths.GetVersionedEntryPoint(root, "1.8.1.2");
                string harmlessExecutable = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "where.exe");
                File.Copy(harmlessExecutable, targetEntryPoint, overwrite: true);
                WriteTestFile(AppPaths.GetLauncherPath(root), "launcher-unchanged");
                VersionedLayoutStore.WriteState(dataRoot, new VersionedInstallState
                {
                    ActiveVersion = "1.8.1.4",
                    ActivePath = VersionedLayoutStore.NormalizeActiveRelativePath("1.8.1.4")
                });

                AssertEqual(
                    true,
                    InstalledVersionManager.TryPrepareInstalledVersionSwitch(
                        "1.8.1.2",
                        out string prepareError,
                        currentRuntime),
                    "local version switch prepares transaction: " + prepareError);
                VersionedPendingTransaction pending = VersionedLayoutStore.ReadPending(dataRoot);
                AssertEqual("1.8.1.2", pending?.TargetVersion, "pending target version");
                AssertEqual(
                    VersionedLayoutStore.NormalizeActiveRelativePath("1.8.1.2"),
                    pending?.TargetPath,
                    "pending target path");
                AssertEqual(null, pending?.LauncherCandidatePath, "local switch has no launcher download");
                AssertEqual(null, pending?.LauncherSha256, "local switch has no launcher hash");

                AssertEqual(
                    false,
                    InstalledVersionManager.TryPrepareInstalledVersionSwitch(
                        "1.8.1.3",
                        out string currentError,
                        currentRuntime),
                    "switching to currently running version is rejected");
                Check(currentError.Contains("当前"), "current-version rejection should be descriptive");
                AssertEqual(
                    false,
                    InstalledVersionManager.TryPrepareInstalledVersionSwitch(
                        "1.8.1.99",
                        out _,
                        currentRuntime),
                    "missing local version is rejected");
                AssertEqual(
                    false,
                    InstalledVersionManager.TryPrepareInstalledVersionSwitch(
                        "../1.8.1.2",
                        out _,
                        currentRuntime),
                    "unsafe version name is rejected");
                AssertEqual(
                    "1.8.1.2",
                    VersionedLayoutStore.ReadPending(dataRoot)?.TargetVersion,
                    "rejected switch attempts do not overwrite pending transaction");

                bool handled = VersionedUpdateManager.TryHandleLayoutUpdateCommand(
                    new[]
                    {
                        "--layout-update-mode",
                        $"--layout-root={root}",
                        $"{AppPaths.DataRootArgumentPrefix}{dataRoot}",
                        "--target-version=1.8.1.2",
                        "--old-process-id=-1",
                        "--is-silence=true"
                    },
                    out int exitCode);
                AssertEqual(true, handled, "local switch layout command handled");
                AssertEqual(0, exitCode, "local switch layout command exit code");
                AssertEqual(
                    "1.8.1.2",
                    VersionedLayoutStore.ReadState(dataRoot)?.ActiveVersion,
                    "local switch updates active version");
                AssertEqual(
                    "1.8.1.4",
                    VersionedLayoutStore.ReadState(dataRoot)?.PreviousVersion,
                    "local switch records previous version");
                AssertEqual(null, VersionedLayoutStore.ReadPending(dataRoot),
                    "local switch consumes pending transaction");
                AssertEqual(
                    "launcher-unchanged",
                    File.ReadAllText(AppPaths.GetLauncherPath(root)),
                    "local switch does not replace root launcher");
                Thread.Sleep(500);
            }
            finally
            {
                App.RootPath = previousRoot;
                App.InstallRootPath = previousInstallRoot;
            }
        }

        private static void LayoutUpdateCommandSwitchesStateAndLauncher()
        {
            // Keep the executable path below Windows' legacy MAX_PATH limit: CreateProcess
            // does not accept the same long paths that File.Move/File.Copy support.
            string root = Path.Combine(App.InstallRootPath, "lc-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(root);
            string dataRoot = Path.Combine(root, "data");
            string previousRoot = App.RootPath;
            string previousInstallRoot = App.InstallRootPath;
            try
            {
                App.InstallRootPath = root;
                App.RootPath = dataRoot;
                const string version = "1.8.1.6";
                WriteCompleteFakeAppDirectory(root, version);

                string candidateRelative = Path.Combine("Update", "payload", version, "launcher.exe");
                string candidatePath = Path.Combine(dataRoot, candidateRelative);
                Directory.CreateDirectory(Path.GetDirectoryName(candidatePath));
                string harmlessExecutable = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.System),
                    "where.exe");
                File.Copy(harmlessExecutable, candidatePath, overwrite: true);
                string candidateHash = VersionedUpdatePlan.ComputeFileSha256(candidatePath);

                VersionedLayoutStore.WritePending(dataRoot, new VersionedPendingTransaction
                {
                    TargetVersion = version,
                    TargetPath = VersionedLayoutStore.NormalizeActiveRelativePath(version),
                    LauncherCandidatePath = candidateRelative.Replace('\\', '/'),
                    LauncherSha256 = candidateHash
                });

                bool handled = VersionedUpdateManager.TryHandleLayoutUpdateCommand(
                    new[]
                    {
                        "--layout-update-mode",
                        $"--layout-root={root}",
                        $"--data-root={dataRoot}",
                        $"--target-version={version}",
                        "--old-process-id=-1",
                        "--is-silence=true"
                    },
                    out int exitCode);

                AssertEqual(true, handled, "layout update command handled");
                if (exitCode != 0)
                {
                    string logs = string.Join(
                        Environment.NewLine,
                        Directory.GetFiles(AppPaths.GetAppLogsDirectory(dataRoot), "*.txt")
                            .Select(path =>
                            {
                                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                                using var reader = new StreamReader(stream);
                                return reader.ReadToEnd();
                            }));
                    throw new InvalidOperationException("layout update command failed: " + logs);
                }
                AssertEqual(0, exitCode, "layout update transaction exit code");
                AssertEqual(version, VersionedLayoutStore.ReadState(dataRoot)?.ActiveVersion, "state switched");
                AssertEqual(null, VersionedLayoutStore.ReadPending(dataRoot), "pending transaction consumed");
                AssertEqual(
                    candidateHash,
                    VersionedUpdatePlan.ComputeFileSha256(AppPaths.GetLauncherPath(root)),
                    "root launcher switched");
                Thread.Sleep(1000);
            }
            finally
            {
                App.RootPath = previousRoot;
                App.InstallRootPath = previousInstallRoot;
            }
        }

        private static VersionedUpdateManifest CreateValidManifest(string version)
        {
            return new VersionedUpdateManifest
            {
                SchemaVersion = 1,
                Version = version,
                Branch = "net10",
                Architecture = "x64",
                Runtime = "self-contained",
                PackageName = $"InkCanvasForClass.CE.{version}-x64-selfcontained-net10.zip",
                PackageSha256 = new string('a', 64),
                EntryPoint = $"app-{version}/InkCanvasForClass.exe",
                Launcher = "InkCanvasForClass.exe",
                Files = new List<VersionedUpdateFile>
                {
                    CreateFile(
                        "InkCanvasForClass.exe",
                        "InkCanvasForClass.exe",
                        null,
                        "launcher-test"),
                    CreateFile(
                        $"app-{version}/InkCanvasForClass.exe",
                        $"app-{version}/InkCanvasForClass.exe",
                        null,
                        "app-test"),
                    CreateFile(
                        $"app-{version}/InkCanvasForClass.dll",
                        $"app-{version}/InkCanvasForClass.dll",
                        null,
                        "app-library-test"),
                    CreateFile(
                        $"app-{version}/InkCanvasForClass.runtimeconfig.json",
                        $"app-{version}/InkCanvasForClass.runtimeconfig.json",
                        null,
                        "{}"),
                    CreateFile(
                        $"app-{version}/InkCanvasForClass.deps.json",
                        $"app-{version}/InkCanvasForClass.deps.json",
                        null,
                        "{}")
                }
            };
        }

        private static VersionedUpdateFile CreateFile(
            string finalPath,
            string archivePath,
            string hashSourcePath,
            string content = null)
        {
            string sha;
            if (content != null)
                sha = ComputeSha256(System.Text.Encoding.UTF8.GetBytes(content));
            else if (hashSourcePath != null)
                sha = VersionedUpdatePlan.ComputeFileSha256(hashSourcePath);
            else
                sha = ComputeSha256(Array.Empty<byte>());

            return new VersionedUpdateFile
            {
                Path = finalPath,
                ArchivePath = archivePath,
                Sha256 = sha,
                Size = 1,
                CompressedSize = 1,
                CompressionMethod = 8,
                DataOffset = 0
            };
        }

        private static string CreateCaseDirectory(string name)
        {
            string path = Path.Combine(App.RootPath, "versioned-update-tests", name, Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(path);
            return path;
        }

        private static string ComputeSha256(byte[] data)
        {
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(data)).ToLowerInvariant();
        }

        private static VersionedUpdateFile BuildManifestFile(
            string finalPath,
            Dictionary<string, byte[]> archiveFiles,
            Dictionary<string, ZipEntrySlice> zipEntries)
        {
            string archivePath = finalPath;

            byte[] data = archiveFiles[archivePath];
            var slice = zipEntries[archivePath];
            return new VersionedUpdateFile
            {
                Path = finalPath,
                ArchivePath = archivePath,
                Size = data.Length,
                CompressedSize = slice.CompressedSize,
                CompressionMethod = slice.CompressionMethod,
                DataOffset = slice.DataOffset,
                Crc32 = slice.Crc32,
                Sha256 = ComputeSha256(data)
            };
        }

        private static Dictionary<string, ZipEntrySlice> ReadZipEntries(byte[] zipBytes)
        {
            int eocd = -1;
            for (int i = zipBytes.Length - 22; i >= 0; i--)
            {
                if (BitConverter.ToUInt32(zipBytes, i) == 0x06054b50)
                {
                    eocd = i;
                    break;
                }
            }
            if (eocd < 0) throw new InvalidDataException("test ZIP EOCD missing");
            ushort count = BitConverter.ToUInt16(zipBytes, eocd + 10);
            uint centralOffset = BitConverter.ToUInt32(zipBytes, eocd + 16);
            var result = new Dictionary<string, ZipEntrySlice>(StringComparer.Ordinal);
            int position = checked((int)centralOffset);
            for (int i = 0; i < count; i++)
            {
                if (BitConverter.ToUInt32(zipBytes, position) != 0x02014b50)
                    throw new InvalidDataException("test ZIP central header missing");
                ushort method = BitConverter.ToUInt16(zipBytes, position + 10);
                uint crc = BitConverter.ToUInt32(zipBytes, position + 16);
                uint compressedSize = BitConverter.ToUInt32(zipBytes, position + 20);
                ushort nameLength = BitConverter.ToUInt16(zipBytes, position + 28);
                ushort extraLength = BitConverter.ToUInt16(zipBytes, position + 30);
                ushort commentLength = BitConverter.ToUInt16(zipBytes, position + 32);
                uint localOffset = BitConverter.ToUInt32(zipBytes, position + 42);
                string name = System.Text.Encoding.UTF8.GetString(
                    zipBytes,
                    position + 46,
                    nameLength);

                int local = checked((int)localOffset);
                ushort localNameLength = BitConverter.ToUInt16(zipBytes, local + 26);
                ushort localExtraLength = BitConverter.ToUInt16(zipBytes, local + 28);
                result[name] = new ZipEntrySlice
                {
                    CompressionMethod = method,
                    Crc32 = crc,
                    CompressedSize = compressedSize,
                    DataOffset = local + 30 + localNameLength + localExtraLength
                };
                position += 46 + nameLength + extraLength + commentLength;
            }
            return result;
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void AssertEqual<T>(T expected, T actual, string message)
        {
            if (!EqualityComparer<T>.Default.Equals(expected, actual))
                throw new InvalidOperationException($"{message}: expected '{expected}', actual '{actual}'");
        }

        private sealed class FlakyOnceRangeHandler : HttpMessageHandler
        {
            private readonly RangeResponseHandler _inner;
            public int AttemptCount { get; private set; }

            public FlakyOnceRangeHandler(byte[] data)
            {
                _inner = new RangeResponseHandler(data);
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                AttemptCount++;
                if (AttemptCount == 1)
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                    {
                        RequestMessage = request
                    });
                }
                return _inner.ForwardAsync(request, cancellationToken);
            }
        }

        private sealed class RangeResponseHandler : HttpMessageHandler
        {
            private readonly byte[] _data;
            public string LastRangeHeader { get; private set; }
            public List<string> Ranges { get; } = new List<string>();

            public RangeResponseHandler(byte[] data)
            {
                _data = data;
            }

            internal Task<HttpResponseMessage> ForwardAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                return SendAsync(request, cancellationToken);
            }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                var range = request.Headers.Range?.Ranges?.Single();
                if (range?.From == null || range.To == null)
                    throw new InvalidOperationException("Range header missing");

                long start = range.From.Value;
                long end = range.To.Value;
                LastRangeHeader = $"bytes={start}-{end}";
                Ranges.Add(LastRangeHeader);
                int length = checked((int)(end - start + 1));
                byte[] slice = new byte[length];
                Buffer.BlockCopy(_data, checked((int)start), slice, 0, length);

                var response = new HttpResponseMessage(HttpStatusCode.PartialContent)
                {
                    Content = new ByteArrayContent(slice),
                    RequestMessage = request
                };
                response.Content.Headers.ContentRange = new ContentRangeHeaderValue(start, end, _data.Length);
                return Task.FromResult(response);
            }
        }

        private sealed class FailingHttpHandler : HttpMessageHandler
        {
            public int RequestCount { get; private set; }

            protected override Task<HttpResponseMessage> SendAsync(
                HttpRequestMessage request,
                CancellationToken cancellationToken)
            {
                RequestCount++;
                throw new InvalidOperationException("No network request expected when target is already installed");
            }
        }

        private sealed class ZipEntrySlice
        {
            public ushort CompressionMethod { get; set; }
            public uint Crc32 { get; set; }
            public uint CompressedSize { get; set; }
            public long DataOffset { get; set; }
        }
    }
}
