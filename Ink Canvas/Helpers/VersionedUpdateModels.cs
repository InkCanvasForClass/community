using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;

namespace Ink_Canvas.Helpers
{
    internal sealed class VersionedUpdateManifest
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonProperty("version")]
        public string Version { get; set; }

        [JsonProperty("branch")]
        public string Branch { get; set; }

        [JsonProperty("architecture")]
        public string Architecture { get; set; }

        [JsonProperty("runtime")]
        public string Runtime { get; set; }

        [JsonProperty("packageName")]
        public string PackageName { get; set; }

        [JsonProperty("packageSha256")]
        public string PackageSha256 { get; set; }

        [JsonProperty("entryPoint")]
        public string EntryPoint { get; set; }

        [JsonProperty("launcher")]
        public string Launcher { get; set; }

        [JsonProperty("files")]
        public List<VersionedUpdateFile> Files { get; set; } = new List<VersionedUpdateFile>();

        internal bool TryValidate(
            string expectedVersion,
            string expectedBranch,
            string expectedArchitecture,
            string expectedRuntime,
            out string error)
        {
            error = null;
            string normalizedVersion = NormalizeVersion(expectedVersion);

            if (SchemaVersion != 1)
                return Fail("不支持的更新清单版本", out error);
            if (!string.Equals(NormalizeVersion(Version), normalizedVersion, StringComparison.OrdinalIgnoreCase))
                return Fail($"清单版本 {Version} 与目标版本 {expectedVersion} 不一致", out error);
            if (!string.Equals(Branch, expectedBranch, StringComparison.OrdinalIgnoreCase))
                return Fail($"清单分支 {Branch} 与当前分支 {expectedBranch} 不一致", out error);
            if (!string.Equals(Architecture, expectedArchitecture, StringComparison.OrdinalIgnoreCase))
                return Fail($"清单架构 {Architecture} 与当前选择 {expectedArchitecture} 不一致", out error);
            if (!string.Equals(Runtime, expectedRuntime, StringComparison.OrdinalIgnoreCase))
                return Fail($"清单运行时 {Runtime} 与当前选择 {expectedRuntime} 不一致", out error);
            if (!IsSha256(PackageSha256))
                return Fail("清单缺少有效的安装包 SHA-256", out error);
            if (string.IsNullOrWhiteSpace(PackageName) ||
                !PackageName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                return Fail("清单缺少有效的安装包文件名", out error);
            if (Files == null || Files.Count == 0 || Files.Count > 10000)
                return Fail("清单文件数量无效", out error);

            string expectedEntryPoint = $"{AppPaths.VersionedAppDirectoryPrefix}{normalizedVersion}/{AppPaths.LauncherFileName}";
            if (!SafeRelativePathEquals(EntryPoint, expectedEntryPoint))
                return Fail($"清单入口路径无效: {EntryPoint}", out error);
            if (!SafeRelativePathEquals(Launcher, AppPaths.LauncherFileName))
                return Fail($"清单启动器路径无效: {Launcher}", out error);

            var finalPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var archivePaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            bool hasEntryPoint = false;
            bool hasLauncher = false;
            bool hasAppLibrary = false;
            bool hasRuntimeConfig = false;
            bool hasDepsJson = false;

            foreach (var file in Files)
            {
                if (file == null || !TryNormalizeRelativePath(file.Path, out string finalPath))
                    return Fail("清单包含无效的最终文件路径", out error);
                if (!TryNormalizeRelativePath(file.ArchivePath, out _))
                    return Fail($"清单包含无效的安装包路径: {file?.ArchivePath}", out error);
                if (!finalPaths.Add(finalPath))
                    return Fail($"清单包含重复最终路径: {finalPath}", out error);
                if (!archivePaths.Add(file.ArchivePath))
                    return Fail($"清单包含重复安装包路径: {file.ArchivePath}", out error);

                bool isLauncher = string.Equals(finalPath, AppPaths.LauncherFileName, StringComparison.OrdinalIgnoreCase);
                bool isVersionedApp = finalPath.StartsWith(
                    $"{AppPaths.VersionedAppDirectoryPrefix}{normalizedVersion}/",
                    StringComparison.OrdinalIgnoreCase);
                if (!isLauncher && !isVersionedApp)
                    return Fail($"清单不允许写入共享数据目录: {finalPath}", out error);
                if (string.Equals(finalPath, expectedEntryPoint, StringComparison.OrdinalIgnoreCase))
                    hasEntryPoint = true;
                if (isLauncher) hasLauncher = true;
                if (string.Equals(
                        finalPath,
                        $"app-{normalizedVersion}/InkCanvasForClass.dll",
                        StringComparison.OrdinalIgnoreCase))
                    hasAppLibrary = true;
                if (string.Equals(
                        finalPath,
                        $"app-{normalizedVersion}/InkCanvasForClass.runtimeconfig.json",
                        StringComparison.OrdinalIgnoreCase))
                    hasRuntimeConfig = true;
                if (string.Equals(
                        finalPath,
                        $"app-{normalizedVersion}/InkCanvasForClass.deps.json",
                        StringComparison.OrdinalIgnoreCase))
                    hasDepsJson = true;

                if (file.Size < 0 || file.CompressedSize < 0 || file.DataOffset < 0)
                    return Fail($"清单文件大小无效: {finalPath}", out error);
                if (file.CompressionMethod != 0 && file.CompressionMethod != 8)
                    return Fail($"不支持的 ZIP 压缩方式 {file.CompressionMethod}: {finalPath}", out error);
                if (!IsSha256(file.Sha256))
                    return Fail($"清单文件 SHA-256 无效: {finalPath}", out error);
            }

            if (!hasEntryPoint)
                return Fail("清单未声明版本入口程序", out error);
            if (!hasLauncher)
                return Fail("清单未声明根目录启动器", out error);
            if (!hasAppLibrary)
                return Fail("清单未声明主程序集", out error);
            if (!hasRuntimeConfig)
                return Fail("清单未声明 runtimeconfig.json", out error);
            if (!hasDepsJson)
                return Fail("清单未声明 deps.json", out error);

            return true;
        }

        internal static string NormalizeVersion(string version)
        {
            return (version ?? string.Empty).Trim().TrimStart('v', 'V');
        }

        internal static bool TryNormalizeRelativePath(string path, out string normalized)
        {
            normalized = null;
            if (string.IsNullOrWhiteSpace(path) || path.IndexOf('\0') >= 0) return false;
            string candidate = path.Trim().Replace('\\', '/');
            if (candidate.StartsWith("/", StringComparison.Ordinal) ||
                candidate.Contains(":"))
                return false;

            string[] segments = candidate.Split('/');
            if (segments.Length == 0) return false;
            foreach (string segment in segments)
            {
                if (string.IsNullOrEmpty(segment) || segment == "." || segment == "..")
                    return false;
                if (segment.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                    return false;
            }

            normalized = string.Join("/", segments);
            return true;
        }

        internal static bool IsSha256(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || value.Length != 64) return false;
            return value.All(c => (c >= '0' && c <= '9') ||
                                  (c >= 'a' && c <= 'f') ||
                                  (c >= 'A' && c <= 'F'));
        }

        private static bool SafeRelativePathEquals(string left, string right)
        {
            return TryNormalizeRelativePath(left, out string normalizedLeft) &&
                   string.Equals(normalizedLeft, right, StringComparison.OrdinalIgnoreCase);
        }

        private static bool Fail(string message, out string error)
        {
            error = message;
            return false;
        }
    }

    internal sealed class VersionedReleaseManifest
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; }

        [JsonProperty("version")]
        public string Version { get; set; }

        [JsonProperty("packages")]
        public List<VersionedUpdateManifest> Packages { get; set; } = new List<VersionedUpdateManifest>();

        internal VersionedUpdateManifest SelectPackage(
            string expectedVersion,
            string expectedBranch,
            string expectedArchitecture,
            string expectedRuntime,
            string expectedPackageName)
        {
            if (Packages == null || Packages.Count == 0)
                return null;

            VersionedUpdateManifest fallback = null;
            bool fallbackIsPortable = false;
            foreach (VersionedUpdateManifest package in Packages)
            {
                if (package == null) continue;
                if (string.IsNullOrWhiteSpace(package.Version))
                    package.Version = Version;
                if (!package.TryValidate(
                        expectedVersion,
                        expectedBranch,
                        expectedArchitecture,
                        expectedRuntime,
                        out _))
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(expectedPackageName) &&
                    string.Equals(package.PackageName, expectedPackageName, StringComparison.OrdinalIgnoreCase))
                {
                    return package;
                }

                if (!string.IsNullOrWhiteSpace(expectedPackageName))
                    continue;

                bool isPortable = package.PackageName != null &&
                                  package.PackageName.IndexOf("-portable-", StringComparison.OrdinalIgnoreCase) >= 0;
                if (fallback == null || (fallbackIsPortable && !isPortable))
                {
                    fallback = package;
                    fallbackIsPortable = isPortable;
                }
            }

            return fallback;
        }
    }

    internal sealed class VersionedUpdateFile
    {
        [JsonProperty("path")]
        public string Path { get; set; }

        [JsonProperty("archivePath")]
        public string ArchivePath { get; set; }

        [JsonProperty("size")]
        public long Size { get; set; }

        [JsonProperty("sha256")]
        public string Sha256 { get; set; }

        [JsonProperty("compressedSize")]
        public long CompressedSize { get; set; }

        [JsonProperty("compressionMethod")]
        public int CompressionMethod { get; set; }

        [JsonProperty("dataOffset")]
        public long DataOffset { get; set; }

        [JsonProperty("crc32")]
        public uint Crc32 { get; set; }
    }

    internal enum VersionedUpdateFileAction
    {
        Unchanged,
        ReuseCurrentRuntime,
        Download
    }

    internal sealed class VersionedUpdateFilePlan
    {
        public VersionedUpdateFile Entry { get; set; }
        public VersionedUpdateFileAction Action { get; set; }
        public bool IsLauncher { get; set; }
        public string FinalPath { get; set; }
        public string StagingPath { get; set; }
        public string SourcePath { get; set; }
    }

    internal sealed class VersionedUpdatePlan
    {
        public List<VersionedUpdateFilePlan> Files { get; set; } = new List<VersionedUpdateFilePlan>();
        public long DownloadBytes { get; set; }
        public int DownloadCount { get; set; }
        public int ReusedCount { get; set; }

        internal static VersionedUpdatePlan Build(
            VersionedUpdateManifest manifest,
            string rootPath,
            string currentRuntimeDirectory,
            string stagingDirectory,
            string launcherStagingPath)
        {
            string version = VersionedUpdateManifest.NormalizeVersion(manifest.Version);
            string appPrefix = $"{AppPaths.VersionedAppDirectoryPrefix}{version}/";
            string targetAppDirectory = AppPaths.GetVersionedAppDirectory(rootPath, version);
            string launcherPath = AppPaths.GetLauncherPath(rootPath);
            string normalizedCurrentRuntime = string.IsNullOrWhiteSpace(currentRuntimeDirectory)
                ? null
                : AppPaths.NormalizeDirectory(currentRuntimeDirectory);

            var plan = new VersionedUpdatePlan();
            foreach (var entry in manifest.Files ?? new List<VersionedUpdateFile>())
            {
                if (!VersionedUpdateManifest.TryNormalizeRelativePath(entry.Path, out string normalizedFinalPath))
                    throw new InvalidDataException($"无效清单路径: {entry.Path}");

                bool isLauncher = string.Equals(normalizedFinalPath, AppPaths.LauncherFileName, StringComparison.OrdinalIgnoreCase);
                string relativeAppPath = null;
                string finalPath;
                string stagingPath;
                if (isLauncher)
                {
                    finalPath = launcherPath;
                    stagingPath = launcherStagingPath;
                }
                else
                {
                    relativeAppPath = normalizedFinalPath.Substring(appPrefix.Length).Replace('/', Path.DirectorySeparatorChar);
                    finalPath = Path.Combine(targetAppDirectory, relativeAppPath);
                    stagingPath = Path.Combine(stagingDirectory, relativeAppPath);
                }

                var filePlan = new VersionedUpdateFilePlan
                {
                    Entry = entry,
                    IsLauncher = isLauncher,
                    FinalPath = finalPath,
                    StagingPath = stagingPath,
                    Action = VersionedUpdateFileAction.Download
                };

                if (FileMatchesSha256(finalPath, entry.Sha256))
                {
                    filePlan.Action = VersionedUpdateFileAction.Unchanged;
                }
                else if (!isLauncher && !string.IsNullOrWhiteSpace(normalizedCurrentRuntime) && relativeAppPath != null)
                {
                    string currentCandidate = Path.Combine(normalizedCurrentRuntime, relativeAppPath);
                    if (!string.Equals(
                            Path.GetFullPath(currentCandidate),
                            Path.GetFullPath(finalPath),
                            StringComparison.OrdinalIgnoreCase) &&
                        FileMatchesSha256(currentCandidate, entry.Sha256))
                    {
                        filePlan.SourcePath = currentCandidate;
                        filePlan.Action = VersionedUpdateFileAction.ReuseCurrentRuntime;
                    }
                }

                if (filePlan.Action == VersionedUpdateFileAction.Download)
                {
                    plan.DownloadCount++;
                    plan.DownloadBytes += Math.Max(0, entry.CompressedSize);
                }
                else if (filePlan.Action == VersionedUpdateFileAction.ReuseCurrentRuntime)
                {
                    plan.ReusedCount++;
                }

                plan.Files.Add(filePlan);
            }

            return plan;
        }

        internal static bool FileMatchesSha256(string path, string expectedSha256)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !VersionedUpdateManifest.IsSha256(expectedSha256))
                    return false;
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var sha = SHA256.Create();
                string actual = Convert.ToHexString(sha.ComputeHash(stream));
                return string.Equals(actual, expectedSha256, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        internal static string ComputeFileSha256(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var sha = SHA256.Create();
            return Convert.ToHexString(sha.ComputeHash(stream)).ToLowerInvariant();
        }
    }

    internal sealed class VersionedInstallState
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonProperty("activeVersion")]
        public string ActiveVersion { get; set; }

        [JsonProperty("activePath")]
        public string ActivePath { get; set; }

        [JsonProperty("previousVersion")]
        public string PreviousVersion { get; set; }

        [JsonProperty("updatedAtUtc")]
        public DateTime UpdatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    internal sealed class VersionedPendingTransaction
    {
        [JsonProperty("schemaVersion")]
        public int SchemaVersion { get; set; } = 1;

        [JsonProperty("targetVersion")]
        public string TargetVersion { get; set; }

        [JsonProperty("targetPath")]
        public string TargetPath { get; set; }

        [JsonProperty("appCandidatePath")]
        public string AppCandidatePath { get; set; }

        [JsonProperty("launcherCandidatePath")]
        public string LauncherCandidatePath { get; set; }

        [JsonProperty("launcherSha256")]
        public string LauncherSha256 { get; set; }

        [JsonProperty("createdAtUtc")]
        public DateTime CreatedAtUtc { get; set; } = DateTime.UtcNow;
    }

    internal static class VersionedLayoutStore
    {
        private static readonly Encoding Utf8NoBom = new UTF8Encoding(false);

        internal static VersionedInstallState ReadState(string rootPath)
        {
            return ReadJson<VersionedInstallState>(AppPaths.GetStateFilePath(rootPath));
        }

        internal static VersionedPendingTransaction ReadPending(string rootPath)
        {
            return ReadJson<VersionedPendingTransaction>(AppPaths.GetPendingTransactionFilePath(rootPath));
        }

        internal static void WriteState(string rootPath, VersionedInstallState state)
        {
            WriteJsonAtomic(AppPaths.GetStateFilePath(rootPath), state);
        }

        internal static void WritePending(string rootPath, VersionedPendingTransaction pending)
        {
            WriteJsonAtomic(AppPaths.GetPendingTransactionFilePath(rootPath), pending);
        }

        internal static void DeletePending(string rootPath)
        {
            try
            {
                string path = AppPaths.GetPendingTransactionFilePath(rootPath);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        internal static string NormalizeActiveRelativePath(string version)
        {
            return $"{AppPaths.VersionedAppDirectoryPrefix}{VersionedUpdateManifest.NormalizeVersion(version)}/{AppPaths.LauncherFileName}";
        }

        private static T ReadJson<T>(string path) where T : class
        {
            try
            {
                if (!File.Exists(path)) return null;
                return JsonConvert.DeserializeObject<T>(File.ReadAllText(path, Utf8NoBom));
            }
            catch
            {
                return null;
            }
        }

        private static void WriteJsonAtomic(string path, object value)
        {
            string directory = Path.GetDirectoryName(path);
            if (!Directory.Exists(directory)) Directory.CreateDirectory(directory);
            string tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(tempPath, JsonConvert.SerializeObject(value, Formatting.Indented), Utf8NoBom);

            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tempPath, path, null, ignoreMetadataErrors: true);
                    return;
                }
                catch
                {
                    try
                    {
                        File.Copy(tempPath, path, overwrite: true);
                        File.Delete(tempPath);
                        return;
                    }
                    catch
                    {
                        if (File.Exists(tempPath)) File.Delete(tempPath);
                        throw;
                    }
                }
            }

            File.Move(tempPath, path);
        }
    }
}
