using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Ink_Canvas.Helpers
{
    internal sealed class InstalledAppVersion
    {
        public string Version { get; set; }
        public string DisplayVersion { get; set; }
        public string CommitHash { get; set; }
        public string DirectoryPath { get; set; }
        public long SizeBytes { get; set; }
        public bool IsActive { get; set; }
        public bool IsCurrentProcess { get; set; }
        public bool IsPendingTarget { get; set; }
    }

    internal sealed class InstalledVersionCleanupPlan
    {
        public List<InstalledAppVersion> InstalledVersions { get; } = new List<InstalledAppVersion>();
        public List<InstalledAppVersion> VersionsToDelete { get; } = new List<InstalledAppVersion>();
        public List<InstalledAppVersion> VersionsToKeep { get; } = new List<InstalledAppVersion>();
        public long ReclaimableBytes => VersionsToDelete.Sum(version => version.SizeBytes);
    }

    internal sealed class InstalledVersionCleanupResult
    {
        public List<string> DeletedVersions { get; } = new List<string>();
        public List<string> KeptVersions { get; } = new List<string>();
        public List<string> FailedVersions { get; } = new List<string>();
        public long FreedBytes { get; set; }
        public bool HasFailures => FailedVersions.Count > 0;
    }

    internal static class InstalledVersionManager
    {
        internal const int DefaultRetainedOldVersions = 3;
        internal const int MaxRetainedOldVersions = 10;
        private static readonly object VersionMutationGate = new object();

        internal static string GetCurrentRuntimeVersion(
            string installRoot,
            string currentRuntimeDirectory = null)
        {
            if (string.IsNullOrWhiteSpace(installRoot)) return null;

            try
            {
                string root = AppPaths.NormalizeDirectory(installRoot);
                string runtime = AppPaths.NormalizeDirectory(
                    string.IsNullOrWhiteSpace(currentRuntimeDirectory)
                        ? AppContext.BaseDirectory
                        : currentRuntimeDirectory);
                if (!AppPaths.IsPathWithin(root, runtime)) return null;

                var runtimeInfo = new DirectoryInfo(runtime);
                if (runtimeInfo.Parent == null ||
                    !string.Equals(
                        AppPaths.NormalizeDirectory(runtimeInfo.Parent.FullName),
                        root,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }

                string version = AppPaths.GetVersionFromAppDirectoryName(runtimeInfo.Name);
                return AppPaths.IsSafeVersionName(version)
                    ? VersionedUpdateManifest.NormalizeVersion(version)
                    : null;
            }
            catch
            {
                return null;
            }
        }

        internal static bool TryInspectInstalledAppDirectory(
            string appDirectory,
            string expectedVersion,
            out string displayVersion,
            out string commitHash,
            out string error)
        {
            displayVersion = null;
            commitHash = null;
            error = null;
            expectedVersion = VersionedUpdateManifest.NormalizeVersion(expectedVersion);
            if (string.IsNullOrWhiteSpace(appDirectory) ||
                !Directory.Exists(appDirectory) ||
                !AppPaths.IsSafeVersionName(expectedVersion))
            {
                error = "版本目录不存在或版本号无效";
                return false;
            }

            string[] requiredFiles =
            {
                AppPaths.LauncherFileName,
                "InkCanvasForClass.dll",
                "InkCanvasForClass.runtimeconfig.json",
                "InkCanvasForClass.deps.json"
            };
            foreach (string fileName in requiredFiles)
            {
                string path = Path.Combine(appDirectory, fileName);
                if (!File.Exists(path))
                {
                    error = "缺少文件: " + fileName;
                    return false;
                }
            }

            string appDllPath = Path.Combine(appDirectory, "InkCanvasForClass.dll");
            if (AppVersionFormatter.TryReadFileMetadata(
                    appDllPath,
                    out string metadataReleaseTag,
                    out string metadataDisplayVersion,
                    out string metadataCommit))
            {
                if (!string.Equals(metadataReleaseTag, expectedVersion, StringComparison.OrdinalIgnoreCase))
                {
                    displayVersion = metadataDisplayVersion;
                    commitHash = metadataCommit;
                    error = $"程序集版本 {metadataDisplayVersion} 与目录版本 {expectedVersion} 不一致";
                    return false;
                }
                displayVersion = metadataDisplayVersion;
                commitHash = metadataCommit;
            }
            else
            {
                displayVersion = expectedVersion;
            }

            return true;
        }

        internal static IReadOnlyList<InstalledAppVersion> ListInstalledVersions(
            string installRoot,
            string dataRoot = null,
            string currentRuntimeDirectory = null)
        {
            lock (VersionMutationGate)
            {
                return ListInstalledVersionsCore(installRoot, dataRoot, currentRuntimeDirectory);
            }
        }

        private static IReadOnlyList<InstalledAppVersion> ListInstalledVersionsCore(
            string installRoot,
            string dataRoot = null,
            string currentRuntimeDirectory = null)
        {
            var result = new List<InstalledAppVersion>();
            if (string.IsNullOrWhiteSpace(installRoot)) return result;

            string root;
            try
            {
                root = AppPaths.NormalizeDirectory(installRoot);
            }
            catch
            {
                return result;
            }
            if (!Directory.Exists(root)) return result;

            VersionedInstallState state = string.IsNullOrWhiteSpace(dataRoot)
                ? null
                : VersionedLayoutStore.ReadState(dataRoot);
            VersionedPendingTransaction pending = string.IsNullOrWhiteSpace(dataRoot)
                ? null
                : VersionedLayoutStore.ReadPending(dataRoot);

            string currentVersion = GetCurrentRuntimeVersion(root, currentRuntimeDirectory);
            string stateActiveVersion = NormalizeSafeVersion(state?.ActiveVersion);
            string pendingVersion = NormalizeSafeVersion(pending?.TargetVersion);
            string activeVersion = !string.IsNullOrWhiteSpace(currentVersion)
                ? currentVersion
                : stateActiveVersion;

            try
            {
                foreach (string directory in Directory.EnumerateDirectories(root))
                {
                    string directoryName = Path.GetFileName(directory);
                    if (!AppPaths.IsVersionedAppDirectoryName(directoryName)) continue;

                    string entryPoint = Path.Combine(directory, AppPaths.LauncherFileName);
                    if (!File.Exists(entryPoint)) continue;

                    string version = VersionedUpdateManifest.NormalizeVersion(
                        AppPaths.GetVersionFromAppDirectoryName(directoryName));
                    if (!AppPaths.IsSafeVersionName(version)) continue;
                    if (!TryInspectInstalledAppDirectory(
                            directory,
                            version,
                            out string displayVersion,
                            out string commitHash,
                            out _))
                    {
                        continue;
                    }

                    result.Add(new InstalledAppVersion
                    {
                        Version = version,
                        DisplayVersion = displayVersion,
                        CommitHash = commitHash,
                        DirectoryPath = AppPaths.NormalizeDirectory(directory),
                        SizeBytes = TryGetDirectorySize(directory),
                        IsCurrentProcess = VersionsEqual(version, currentVersion),
                        IsActive = VersionsEqual(version, activeVersion),
                        IsPendingTarget = VersionsEqual(version, pendingVersion)
                    });
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }

            return result
                .OrderByDescending(version => ParseVersionForSorting(version.Version))
                .ThenByDescending(version => version.Version, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        internal static InstalledVersionCleanupPlan PlanCleanupOldVersions(
            string installRoot,
            string dataRoot,
            int keepOldVersions,
            string currentRuntimeDirectory = null,
            IEnumerable<string> protectedVersions = null)
        {
            int keepCount = Math.Max(0, Math.Min(MaxRetainedOldVersions, keepOldVersions));
            var plan = new InstalledVersionCleanupPlan();
            var installed = ListInstalledVersions(installRoot, dataRoot, currentRuntimeDirectory);
            plan.InstalledVersions.AddRange(installed);

            string currentRuntimeVersion = GetCurrentRuntimeVersion(installRoot, currentRuntimeDirectory);
            string stateActiveVersion = NormalizeSafeVersion(
                string.IsNullOrWhiteSpace(dataRoot)
                    ? null
                    : VersionedLayoutStore.ReadState(dataRoot)?.ActiveVersion);
            string pendingVersion = NormalizeSafeVersion(
                string.IsNullOrWhiteSpace(dataRoot)
                    ? null
                    : VersionedLayoutStore.ReadPending(dataRoot)?.TargetVersion);

            var keepSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            AddIfValid(keepSet, currentRuntimeVersion);
            AddIfValid(keepSet, stateActiveVersion);
            AddIfValid(keepSet, pendingVersion);
            if (protectedVersions != null)
            {
                foreach (string version in protectedVersions)
                    AddIfValid(keepSet, NormalizeSafeVersion(version));
            }

            foreach (InstalledAppVersion version in installed)
            {
                if (version.IsActive || version.IsCurrentProcess || version.IsPendingTarget)
                    keepSet.Add(version.Version);
            }

            int retainedOldCount = 0;
            foreach (InstalledAppVersion version in installed)
            {
                if (keepSet.Contains(version.Version)) continue;
                if (retainedOldCount >= keepCount) break;
                keepSet.Add(version.Version);
                retainedOldCount++;
            }

            foreach (InstalledAppVersion version in installed)
            {
                if (keepSet.Contains(version.Version))
                    plan.VersionsToKeep.Add(version);
                else
                    plan.VersionsToDelete.Add(version);
            }

            return plan;
        }

        internal static InstalledVersionCleanupResult CleanupOldVersions(
            string installRoot,
            string dataRoot,
            int keepOldVersions,
            string currentRuntimeDirectory = null,
            IEnumerable<string> protectedVersions = null)
        {
            lock (VersionMutationGate)
            {
                return CleanupOldVersionsCore(
                    installRoot,
                    dataRoot,
                    keepOldVersions,
                    currentRuntimeDirectory,
                    protectedVersions);
            }
        }

        private static InstalledVersionCleanupResult CleanupOldVersionsCore(
            string installRoot,
            string dataRoot,
            int keepOldVersions,
            string currentRuntimeDirectory = null,
            IEnumerable<string> protectedVersions = null)
        {
            var result = new InstalledVersionCleanupResult();
            string root;
            try
            {
                root = AppPaths.NormalizeDirectory(installRoot);
            }
            catch
            {
                return result;
            }
            if (!Directory.Exists(root)) return result;

            InstalledVersionCleanupPlan plan = PlanCleanupOldVersions(
                root,
                dataRoot,
                keepOldVersions,
                currentRuntimeDirectory,
                protectedVersions);

            foreach (InstalledAppVersion kept in plan.VersionsToKeep)
                result.KeptVersions.Add(kept.Version);

            foreach (InstalledAppVersion outdated in plan.VersionsToDelete)
            {
                if (!IsSafeVersionDirectoryForCleanup(root, outdated.DirectoryPath))
                {
                    result.FailedVersions.Add(outdated.Version);
                    continue;
                }

                try
                {
                    Directory.Delete(outdated.DirectoryPath, recursive: true);
                    if (Directory.Exists(outdated.DirectoryPath))
                        throw new IOException("版本目录仍然存在");
                    result.DeletedVersions.Add(outdated.Version);
                    result.FreedBytes += outdated.SizeBytes;
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(ex);
                    result.FailedVersions.Add(outdated.Version);
                }
            }

            return result;
        }

        internal static bool TryPrepareInstalledVersionSwitch(
            string version,
            out string error,
            string currentRuntimeDirectory = null)
        {
            lock (VersionMutationGate)
            {
                return TryPrepareInstalledVersionSwitchCore(version, out error, currentRuntimeDirectory);
            }
        }

        private static bool TryPrepareInstalledVersionSwitchCore(
            string version,
            out string error,
            string currentRuntimeDirectory = null)
        {
            error = null;
            version = VersionedUpdateManifest.NormalizeVersion(version);
            if (!AppPaths.IsSafeVersionName(version))
            {
                error = "版本号无效";
                return false;
            }

            try
            {
                string installRoot = AppPaths.NormalizeDirectory(App.InstallRootPath);
                string dataRoot = AppPaths.NormalizeDirectory(App.RootPath);
                if (string.IsNullOrWhiteSpace(installRoot) || string.IsNullOrWhiteSpace(dataRoot))
                {
                    error = "无法确定安装目录";
                    return false;
                }

                string currentVersion = GetCurrentRuntimeVersion(installRoot, currentRuntimeDirectory);
                if (VersionsEqual(version, currentVersion))
                {
                    error = $"当前已在使用版本 {version}";
                    return false;
                }

                string appDirectory = AppPaths.GetVersionedAppDirectory(installRoot, version);
                if (!TryInspectInstalledAppDirectory(
                        appDirectory,
                        version,
                        out _,
                        out _,
                        out string validationError))
                {
                    error = $"本地版本 {version} 不可用: {validationError}";
                    return false;
                }

                VersionedLayoutStore.WritePending(dataRoot, new VersionedPendingTransaction
                {
                    SchemaVersion = 1,
                    TargetVersion = version,
                    TargetPath = VersionedLayoutStore.NormalizeActiveRelativePath(version),
                    LauncherCandidatePath = null,
                    LauncherSha256 = null,
                    CreatedAtUtc = DateTime.UtcNow
                });
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        internal static Version ParseVersionForSorting(string version)
        {
            string normalized = VersionedUpdateManifest.NormalizeVersion(version);
            int suffixIndex = normalized.IndexOfAny(new[] { '-', '+' });
            if (suffixIndex >= 0)
                normalized = normalized.Substring(0, suffixIndex);
            return Version.TryParse(normalized, out Version parsed)
                ? parsed
                : new Version(0, 0, 0, 0);
        }

        private static long TryGetDirectorySize(string directory)
        {
            long total = 0;
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                };
                foreach (string file in Directory.EnumerateFiles(directory, "*", options))
                {
                    try
                    {
                        total += new FileInfo(file).Length;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return total;
        }

        private static bool IsSafeVersionDirectoryForCleanup(string installRoot, string directoryPath)
        {
            try
            {
                string root = AppPaths.NormalizeDirectory(installRoot);
                string candidate = AppPaths.NormalizeDirectory(directoryPath);
                if (!AppPaths.IsPathWithin(root, candidate)) return false;
                if (string.Equals(root, candidate, StringComparison.OrdinalIgnoreCase)) return false;

                string parent = Path.GetDirectoryName(candidate);
                if (!string.Equals(
                        AppPaths.NormalizeDirectory(parent),
                        root,
                        StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                string directoryName = Path.GetFileName(candidate);
                if (!AppPaths.IsVersionedAppDirectoryName(directoryName)) return false;
                if (!Directory.Exists(candidate)) return false;

                FileAttributes attributes = new DirectoryInfo(candidate).Attributes;
                return (attributes & FileAttributes.ReparsePoint) == 0;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeSafeVersion(string version)
        {
            string normalized = VersionedUpdateManifest.NormalizeVersion(version);
            return AppPaths.IsSafeVersionName(normalized) ? normalized : null;
        }

        private static void AddIfValid(HashSet<string> versions, string version)
        {
            if (!string.IsNullOrWhiteSpace(version))
                versions.Add(version);
        }

        private static bool VersionsEqual(string left, string right)
        {
            return !string.IsNullOrWhiteSpace(left) &&
                   !string.IsNullOrWhiteSpace(right) &&
                   string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
        }
    }
}
