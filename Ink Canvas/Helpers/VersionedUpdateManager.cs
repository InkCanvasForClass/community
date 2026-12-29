using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Ink_Canvas.Helpers
{
    internal sealed class UpdateDownloadCandidate
    {
        public string GroupName { get; set; }
        public string PackageUrl { get; set; }
        public string ManifestUrl { get; set; }
    }

    internal static class VersionedUpdateManager
    {
        private const int ManifestSchemaVersion = 1;
        private const long MaxManifestBytes = 4 * 1024 * 1024;
        private const int MaxRangeRetriesPerFile = 2;
        private static readonly TimeSpan ManifestTimeout = TimeSpan.FromSeconds(20);
        private static readonly TimeSpan RangeRequestTimeout = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(15);
        private static readonly SemaphoreSlim IncrementalStageGate = new SemaphoreSlim(1, 1);
        private static readonly ConcurrentDictionary<string, string> ExpectedPackageHashes =
            new ConcurrentDictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        [DllImport("Kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool CreateHardLinkW(
            string lpFileName,
            string lpExistingFileName,
            IntPtr lpSecurityAttributes);

        internal static async Task<bool> TryDownloadIncrementalUpdateAsync(
            string version,
            IReadOnlyList<UpdateDownloadCandidate> candidates,
            Action<double, string> progressCallback,
            CancellationToken cancellationToken)
        {
            version = VersionedUpdateManifest.NormalizeVersion(version);
            if (!AppPaths.IsSafeVersionName(version) || candidates == null || candidates.Count == 0)
                return false;

            string installRoot = AppPaths.NormalizeDirectory(App.InstallRootPath);
            string dataRoot = AppPaths.NormalizeDirectory(App.RootPath);
            string branch = AutoUpdateHelper.GetUpdateBranch();
            string architecture = AutoUpdateHelper.GetUpdateArchitectureToken();
            string runtime = AutoUpdateHelper.IsSelfContainedUpdatePackageSelected()
                ? "self-contained"
                : "framework-dependent";

            using var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.None,
                AllowAutoRedirect = true,
                ConnectTimeout = ConnectTimeout
            };
            using var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvasForClass-IncrementalUpdater/1.0");

            var failedPackageUrls = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var candidate in candidates)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (candidate == null) continue;
                List<string> candidateManifestUrls = GetCandidateManifestUrls(candidate);
                if (!IsHttpUrl(candidate.PackageUrl) || candidateManifestUrls.Count == 0)
                    continue;
                if (failedPackageUrls.Contains(candidate.PackageUrl))
                    continue;

                string expectedPackageName = GetExpectedPackageName(candidate.PackageUrl);
                foreach (string manifestUrl in candidateManifestUrls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    progressCallback?.Invoke(0, $"正在读取更新清单（{candidate.GroupName}）");
                    LogHelper.WriteLogToFile($"IncrementalUpdate | 尝试增量清单: {manifestUrl}");

                    VersionedUpdateManifest manifest;
                    try
                    {
                        manifest = await FetchManifestAsync(
                            client,
                            manifestUrl,
                            version,
                            branch,
                            architecture,
                            runtime,
                            expectedPackageName,
                            cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"IncrementalUpdate | 读取更新清单失败（{candidate.GroupName}）: {ex.Message}",
                            LogHelper.LogType.Warning);
                        continue;
                    }

                    if (manifest == null)
                    {
                        LogHelper.WriteLogToFile(
                            $"IncrementalUpdate | {candidate.GroupName} 未提供匹配的更新清单: {manifestUrl}",
                            LogHelper.LogType.Info);
                        continue;
                    }

                    if (!manifest.TryValidate(
                            version,
                            branch,
                            architecture,
                            runtime,
                            out string validationError))
                    {
                        LogHelper.WriteLogToFile(
                            $"IncrementalUpdate | 拒绝不匹配的更新清单（{candidate.GroupName}）: {validationError}",
                            LogHelper.LogType.Warning);
                        continue;
                    }

                    ExpectedPackageHashes[version] = manifest.PackageSha256.ToLowerInvariant();

                    try
                    {
                        bool staged = await StageVersionAsync(
                            installRoot,
                            dataRoot,
                            version,
                            manifest,
                            client,
                            candidate.PackageUrl,
                            progressCallback,
                            cancellationToken).ConfigureAwait(false);
                        if (!staged)
                        {
                            failedPackageUrls.Add(candidate.PackageUrl);
                            break;
                        }

                        progressCallback?.Invoke(100, "增量更新已准备完成");
                        LogHelper.WriteLogToFile(
                            $"IncrementalUpdate | 已从 {candidate.GroupName} 准备版本 {version}，无需下载未变化文件");
                        return true;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (RangeNotSupportedException)
                    {
                        failedPackageUrls.Add(candidate.PackageUrl);
                        LogHelper.WriteLogToFile(
                            $"IncrementalUpdate | {candidate.GroupName} 不支持 ZIP Range 下载，尝试下一条线路或整包",
                            LogHelper.LogType.Warning);
                        break;
                    }
                    catch (Exception ex)
                    {
                        failedPackageUrls.Add(candidate.PackageUrl);
                        LogHelper.WriteLogToFile(
                            $"IncrementalUpdate | {candidate.GroupName} 增量准备失败: {ex.Message}",
                            LogHelper.LogType.Warning);
                        break;
                    }
                }
            }

            return false;
        }

        internal static bool TryGetExpectedPackageSha256(string version, out string sha256)
        {
            return ExpectedPackageHashes.TryGetValue(
                VersionedUpdateManifest.NormalizeVersion(version),
                out sha256);
        }

        internal static void RememberExpectedPackageHash(string version, string sha256)
        {
            version = VersionedUpdateManifest.NormalizeVersion(version);
            if (!AppPaths.IsSafeVersionName(version) ||
                !VersionedUpdateManifest.IsSha256(sha256))
            {
                return;
            }
            ExpectedPackageHashes[version] = sha256.ToLowerInvariant();
        }

        internal static async Task<VersionedUpdateManifest> TryFetchReleasePackageAsync(
            string version,
            string manifestUrl,
            CancellationToken cancellationToken)
        {
            version = VersionedUpdateManifest.NormalizeVersion(version);
            if (!AppPaths.IsSafeVersionName(version) || !IsHttpUrl(manifestUrl))
                return null;

            using var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.None,
                AllowAutoRedirect = true,
                ConnectTimeout = ConnectTimeout
            };
            using var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvasForClass-IncrementalUpdater/1.0");
            return await FetchManifestAsync(
                client,
                manifestUrl,
                version,
                AutoUpdateHelper.GetUpdateBranch(),
                AutoUpdateHelper.GetUpdateArchitectureToken(),
                AutoUpdateHelper.IsSelfContainedUpdatePackageSelected()
                    ? "self-contained"
                    : "framework-dependent",
                null,
                cancellationToken).ConfigureAwait(false);
        }

        internal static bool IsPreparedInstall(string version)
        {
            try
            {
                version = VersionedUpdateManifest.NormalizeVersion(version);
                if (!AppPaths.IsSafeVersionName(version)) return false;
                string installRoot = AppPaths.NormalizeDirectory(App.InstallRootPath);
                string dataRoot = AppPaths.NormalizeDirectory(App.RootPath);
                var pending = VersionedLayoutStore.ReadPending(dataRoot);
                if (pending == null ||
                    !string.Equals(
                        VersionedUpdateManifest.NormalizeVersion(pending.TargetVersion),
                        version,
                        StringComparison.OrdinalIgnoreCase))
                    return false;

                if (!string.IsNullOrWhiteSpace(pending.AppCandidatePath))
                {
                    string candidateDir = ResolveTransactionPath(dataRoot, pending.AppCandidatePath);
                    return !string.IsNullOrWhiteSpace(candidateDir) &&
                           InstalledVersionManager.TryInspectInstalledAppDirectory(
                               candidateDir,
                               version,
                               out _,
                               out _,
                               out _);
                }

                return InstalledVersionManager.TryInspectInstalledAppDirectory(
                    AppPaths.GetVersionedAppDirectory(installRoot, version),
                    version,
                    out _,
                    out _,
                    out _);
            }
            catch
            {
                return false;
            }
        }

        internal static bool TryLaunchPreparedInstall(string version, bool isSilence, out string error)
        {
            error = null;
            try
            {
                version = VersionedUpdateManifest.NormalizeVersion(version);
                if (!IsPreparedInstall(version))
                {
                    error = $"版本 {version} 尚未准备完成";
                    return false;
                }

                string installRoot = AppPaths.NormalizeDirectory(App.InstallRootPath);
                string dataRoot = AppPaths.NormalizeDirectory(App.RootPath);
                var pending = VersionedLayoutStore.ReadPending(dataRoot);
                string entryPoint;
                if (!string.IsNullOrWhiteSpace(pending?.AppCandidatePath))
                {
                    string candidateDir = ResolveTransactionPath(dataRoot, pending.AppCandidatePath);
                    entryPoint = Path.Combine(candidateDir, AppPaths.LauncherFileName);
                }
                else
                {
                    entryPoint = AppPaths.GetVersionedEntryPoint(installRoot, version);
                }
                var startInfo = new ProcessStartInfo(entryPoint)
                {
                    WorkingDirectory = installRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                startInfo.ArgumentList.Add("--layout-update-mode");
                startInfo.ArgumentList.Add($"{AppPaths.DataRootArgumentPrefix}{dataRoot}");
                startInfo.ArgumentList.Add($"{AppPaths.InstallRootArgumentPrefix}{installRoot}");
                startInfo.ArgumentList.Add($"--layout-root={installRoot}");
                startInfo.ArgumentList.Add($"--target-version={version}");
                startInfo.ArgumentList.Add($"--old-process-id={Environment.ProcessId}");
                startInfo.ArgumentList.Add($"--is-silence={isSilence.ToString().ToLowerInvariant()}");

                using Process process = Process.Start(startInfo);
                if (process == null)
                {
                    error = "无法启动更新交接进程";
                    return false;
                }

                for (int i = 0; i < 5; i++)
                {
                    if (process.HasExited)
                    {
                        error = $"更新交接进程提前退出（ExitCode={process.ExitCode}）";
                        return false;
                    }
                    Thread.Sleep(100);
                }

                LogHelper.WriteLogToFile(
                    $"IncrementalUpdate | 已启动版本 {version} 的更新交接进程 PID={process.Id}");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                LogHelper.WriteLogToFile(
                    $"IncrementalUpdate | 启动已准备版本失败: {ex.Message}",
                    LogHelper.LogType.Error);
                return false;
            }
        }

        internal static bool TryLaunchInstalledVersion(string version, bool isSilence, out string error)
        {
            error = null;
            string dataRoot = null;
            VersionedPendingTransaction previousPending = null;
            bool pendingWritten = false;
            try
            {
                version = VersionedUpdateManifest.NormalizeVersion(version);
                dataRoot = AppPaths.NormalizeDirectory(App.RootPath);
                previousPending = VersionedLayoutStore.ReadPending(dataRoot);

                if (!InstalledVersionManager.TryPrepareInstalledVersionSwitch(
                        version,
                        out error,
                        AppContext.BaseDirectory))
                {
                    return false;
                }
                pendingWritten = true;

                string installRoot = AppPaths.NormalizeDirectory(App.InstallRootPath);
                string handoffExecutable = AppPaths.GetCurrentProcessPath();
                if (string.IsNullOrWhiteSpace(handoffExecutable) || !File.Exists(handoffExecutable))
                {
                    error = "无法定位当前程序以启动版本切换进程";
                    RestorePendingAfterFailedLaunch(dataRoot, previousPending);
                    pendingWritten = false;
                    return false;
                }

                // Use the currently running executable so switching to an older app-* directory
                // never depends on that older build understanding the layout handoff arguments.
                var startInfo = new ProcessStartInfo(handoffExecutable)
                {
                    WorkingDirectory = installRoot,
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                startInfo.ArgumentList.Add("--layout-update-mode");
                startInfo.ArgumentList.Add($"{AppPaths.DataRootArgumentPrefix}{dataRoot}");
                startInfo.ArgumentList.Add($"{AppPaths.InstallRootArgumentPrefix}{installRoot}");
                startInfo.ArgumentList.Add($"--layout-root={installRoot}");
                startInfo.ArgumentList.Add($"--target-version={version}");
                startInfo.ArgumentList.Add($"--old-process-id={Environment.ProcessId}");
                startInfo.ArgumentList.Add($"--is-silence={isSilence.ToString().ToLowerInvariant()}");

                using Process process = Process.Start(startInfo);
                if (process == null)
                {
                    error = "无法启动版本切换进程";
                    RestorePendingAfterFailedLaunch(dataRoot, previousPending);
                    pendingWritten = false;
                    return false;
                }

                for (int i = 0; i < 5; i++)
                {
                    if (process.HasExited)
                    {
                        error = $"版本切换进程提前退出（ExitCode={process.ExitCode}）";
                        RestorePendingAfterFailedLaunch(dataRoot, previousPending);
                        pendingWritten = false;
                        return false;
                    }
                    Thread.Sleep(100);
                }

                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 已启动版本 {version} 的本地切换交接进程 PID={process.Id}");
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                if (pendingWritten)
                    RestorePendingAfterFailedLaunch(dataRoot, previousPending);
                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 启动本地版本切换失败: {ex.Message}",
                    LogHelper.LogType.Error);
                return false;
            }
        }

        internal static bool TryHandleLayoutUpdateCommand(string[] args, out int exitCode)
        {
            exitCode = 0;
            if (args == null ||
                !args.Any(a => string.Equals(a, "--layout-update-mode", StringComparison.OrdinalIgnoreCase)))
                return false;

            return RunLayoutUpdateCommand(args, out exitCode);
        }

        internal static void CleanupTemporaryUpdateData()
        {
            try
            {
                string dataRoot = AppPaths.NormalizeDirectory(App.RootPath);
                string installRoot = AppPaths.NormalizeDirectory(App.InstallRootPath);
                if (string.IsNullOrWhiteSpace(dataRoot)) return;

                // A pending transaction means the user downloaded an update but has not confirmed install yet.
                if (File.Exists(AppPaths.GetPendingTransactionFilePath(dataRoot))) return;
                using UpdateInstallGate cleanupGate = UpdateInstallGate.TryAcquire(
                    dataRoot,
                    TimeSpan.FromMilliseconds(100));
                if (cleanupGate == null) return;

                DeleteDirectoryIfExists(AppPaths.GetUpdateCacheDirectory(dataRoot));
                DeleteDirectoryIfExists(AppPaths.GetUpdateStagingDirectory(dataRoot));
                DeleteDirectoryIfExists(AppPaths.GetUpdateTrashDirectory(dataRoot));
                DeleteDirectoryIfExists(AppPaths.GetUpdatePayloadDirectory(dataRoot));
                if (!string.IsNullOrWhiteSpace(installRoot))
                {
                    DeleteDirectoryIfExists(Path.Combine(installRoot, "AutoUpdate"));
                    DeleteDirectoryIfExists(Path.Combine(installRoot, AppPaths.UpdateDirectoryName));
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        internal static async Task<bool> StageVersionAsync(
            string installRoot,
            string dataRoot,
            string version,
            VersionedUpdateManifest manifest,
            HttpClient client,
            string packageUrl,
            Action<double, string> progressCallback,
            CancellationToken cancellationToken,
            string currentRuntimeDirectoryOverride = null)
        {
            if (!IncrementalStageGate.Wait(0))
            {
                LogHelper.WriteLogToFile(
                    "IncrementalUpdate | 已有增量更新准备任务正在进行，忽略重复任务",
                    LogHelper.LogType.Warning);
                return false;
            }

            try
            {
                using UpdateInstallGate installGate = UpdateInstallGate.TryAcquire(
                    dataRoot,
                    TimeSpan.FromSeconds(10));
                if (installGate == null)
                {
                    LogHelper.WriteLogToFile(
                        "IncrementalUpdate | 另一个进程正在准备或安装更新，取消本次增量准备",
                        LogHelper.LogType.Warning);
                    return false;
                }

                return await StageVersionCoreAsync(
                    installRoot,
                    dataRoot,
                    version,
                    manifest,
                    client,
                    packageUrl,
                    progressCallback,
                    cancellationToken,
                    currentRuntimeDirectoryOverride).ConfigureAwait(false);
            }
            finally
            {
                IncrementalStageGate.Release();
            }
        }

        private static async Task<bool> StageVersionCoreAsync(
            string installRoot,
            string dataRoot,
            string version,
            VersionedUpdateManifest manifest,
            HttpClient client,
            string packageUrl,
            Action<double, string> progressCallback,
            CancellationToken cancellationToken,
            string currentRuntimeDirectoryOverride)
        {
            string stagingRoot = Path.Combine(
                AppPaths.GetUpdateStagingDirectory(dataRoot),
                $"{version}-{Guid.NewGuid():N}");
            string stagingAppDirectory = Path.Combine(stagingRoot, "payload");
            string launcherStagingPath = Path.Combine(stagingRoot, "launcher.exe");
            string targetAppDirectory = AppPaths.GetVersionedAppDirectory(installRoot, version);
            string currentRuntimeDirectory = AppPaths.NormalizeDirectory(
                currentRuntimeDirectoryOverride ?? AppContext.BaseDirectory);
            string trashPath = null;
            bool targetWasCreated = false;
            bool committed = false;

            try
            {
                Directory.CreateDirectory(stagingRoot);
                var plan = VersionedUpdatePlan.Build(
                    manifest,
                    installRoot,
                    currentRuntimeDirectory,
                    stagingAppDirectory,
                    launcherStagingPath);

                long totalBytesToDownload = plan.Files
                    .Where(f => f.Action == VersionedUpdateFileAction.Download)
                    .Sum(f => Math.Max(0, f.Entry.Size));
                long downloadedBytes = 0;
                int actionFiles = plan.Files.Count(f => f.Action != VersionedUpdateFileAction.Unchanged);
                LogHelper.WriteLogToFile(
                    $"IncrementalUpdate | 清单 {manifest.Files.Count} 个文件，未变化 {manifest.Files.Count - actionFiles}，复用 {plan.ReusedCount}，需下载 {plan.DownloadCount}（压缩 {plan.DownloadBytes} 字节）");

                foreach (var filePlan in plan.Files)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string displayName = filePlan.IsLauncher
                        ? AppPaths.LauncherFileName
                        : Path.GetFileName(filePlan.FinalPath);

                    if (filePlan.Action == VersionedUpdateFileAction.Unchanged)
                    {
                        if (!filePlan.IsLauncher)
                            LinkOrCopyExisting(filePlan.FinalPath, filePlan.StagingPath);
                        continue;
                    }

                    EnsureParentDirectory(filePlan.StagingPath);
                    if (filePlan.Action == VersionedUpdateFileAction.ReuseCurrentRuntime)
                    {
                        if (!VersionedUpdatePlan.FileMatchesSha256(filePlan.SourcePath, filePlan.Entry.Sha256))
                            throw new InvalidDataException($"本地复用文件校验失败: {filePlan.SourcePath}");
                        LinkOrCopyExisting(filePlan.SourcePath, filePlan.StagingPath);
                        if (!VersionedUpdatePlan.FileMatchesSha256(filePlan.StagingPath, filePlan.Entry.Sha256))
                            throw new InvalidDataException($"复用后的暂存文件校验失败: {displayName}");
                        progressCallback?.Invoke(
                            totalBytesToDownload <= 0 ? 100 : 0,
                            $"复用本地文件: {displayName}");
                        continue;
                    }

                    progressCallback?.Invoke(
                        totalBytesToDownload <= 0 ? 0 : downloadedBytes * 100d / totalBytesToDownload,
                        $"增量下载: {displayName}");

                    await DownloadArchiveEntryAsync(
                        client,
                        packageUrl,
                        filePlan.Entry,
                        filePlan.StagingPath,
                        bytes =>
                        {
                            long current = Interlocked.Add(ref downloadedBytes, bytes);
                            if (totalBytesToDownload > 0)
                            {
                                double percent = Math.Min(100d, current * 100d / totalBytesToDownload);
                                progressCallback?.Invoke(percent, $"增量下载: {displayName}");
                            }
                        },
                        cancellationToken).ConfigureAwait(false);

                    if (!VersionedUpdatePlan.FileMatchesSha256(filePlan.StagingPath, filePlan.Entry.Sha256))
                        throw new InvalidDataException($"下载文件 SHA-256 校验失败: {displayName}");
                }

                bool needsAppSwap = plan.Files.Any(
                    f => !f.IsLauncher && f.Action != VersionedUpdateFileAction.Unchanged);
                bool targetExists = Directory.Exists(targetAppDirectory);
                if (needsAppSwap &&
                    !InstalledVersionManager.TryInspectInstalledAppDirectory(
                        stagingAppDirectory,
                        version,
                        out _,
                        out _,
                        out string stagingValidationError))
                {
                    throw new InvalidDataException(
                        "暂存版本目录不完整: " + stagingValidationError);
                }
                string existingValidationError = null;
                bool existingTargetValid = targetExists &&
                    InstalledVersionManager.TryInspectInstalledAppDirectory(
                        targetAppDirectory,
                        version,
                        out _,
                        out _,
                        out existingValidationError);
                if (!needsAppSwap && !existingTargetValid)
                {
                    throw new InvalidDataException(
                        "已存在版本目录不完整，无法跳过下载: " + (existingValidationError ?? "目录不存在"));
                }

                bool isInPlaceRepair = needsAppSwap && targetExists &&
                    string.Equals(
                        AppPaths.NormalizeDirectory(currentRuntimeDirectory),
                        AppPaths.NormalizeDirectory(targetAppDirectory),
                        StringComparison.OrdinalIgnoreCase);

                string appCandidateRelativePath = null;
                if (isInPlaceRepair)
                {
                    // 修复当前正在运行的版本目录时，无法在旧进程存活期间原地覆盖；
                    // 将完整的修复后目录暂存到 data/Update/payload/<version>/app，由交接进程在旧进程退出后替换。
                    if (!Directory.Exists(stagingAppDirectory))
                        throw new InvalidDataException("更新暂存目录缺少程序文件");

                    string payloadAppDirectory = Path.Combine(
                        AppPaths.GetUpdatePayloadDirectory(dataRoot),
                        version,
                        "app");
                    DeleteDirectoryIfExists(payloadAppDirectory);
                    Directory.CreateDirectory(Path.GetDirectoryName(payloadAppDirectory));
                    MoveDirectoryWithFallback(stagingAppDirectory, payloadAppDirectory);
                    if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                            payloadAppDirectory,
                            version,
                            out _,
                            out _,
                            out string payloadValidationError))
                    {
                        throw new InvalidDataException(
                            "同版本修复候选目录不完整: " + payloadValidationError);
                    }
                    appCandidateRelativePath = Path.Combine(
                        AppPaths.UpdateDirectoryName,
                        "payload",
                        version,
                        "app").Replace('\\', '/');
                }
                else
                {
                    if (needsAppSwap && targetExists)
                    {
                        string trashRoot = AppPaths.GetUpdateTrashDirectory(dataRoot);
                        Directory.CreateDirectory(trashRoot);
                        trashPath = Path.Combine(trashRoot, $"{version}-{Guid.NewGuid():N}");
                        MoveDirectoryWithFallback(targetAppDirectory, trashPath);
                    }

                    if (needsAppSwap || !targetExists)
                    {
                        if (!Directory.Exists(stagingAppDirectory))
                            throw new InvalidDataException("更新暂存目录缺少程序文件");
                        Directory.CreateDirectory(Path.GetDirectoryName(targetAppDirectory));
                        try
                        {
                            MoveDirectoryWithFallback(stagingAppDirectory, targetAppDirectory);
                            targetWasCreated = true;
                        }
                        catch
                        {
                            if (!string.IsNullOrWhiteSpace(trashPath) &&
                                Directory.Exists(trashPath) &&
                                !Directory.Exists(targetAppDirectory))
                            {
                                MoveDirectoryWithFallback(trashPath, targetAppDirectory);
                            }
                            throw;
                        }
                    }

                    if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                            targetAppDirectory,
                            version,
                            out _,
                            out _,
                            out string targetValidationError))
                    {
                        throw new InvalidDataException(
                            "切换后的版本目录不完整: " + targetValidationError);
                    }
                }

                string launcherCandidateRelativePath = null;
                var launcherPlan = plan.Files.FirstOrDefault(f => f.IsLauncher);
                if (launcherPlan != null &&
                    launcherPlan.Action == VersionedUpdateFileAction.Download)
                {
                    string payloadDirectory = Path.Combine(
                        AppPaths.GetUpdatePayloadDirectory(dataRoot),
                        version);
                    Directory.CreateDirectory(payloadDirectory);
                    string destination = Path.Combine(payloadDirectory, "launcher.exe");
                    File.Copy(launcherStagingPath, destination, overwrite: true);
                    if (!VersionedUpdatePlan.FileMatchesSha256(destination, launcherPlan.Entry.Sha256))
                        throw new InvalidDataException("启动器候选文件 SHA-256 校验失败");
                    launcherCandidateRelativePath = Path.Combine(
                        AppPaths.UpdateDirectoryName,
                        "payload",
                        version,
                        "launcher.exe").Replace('\\', '/');
                }

                var pending = new VersionedPendingTransaction
                {
                    SchemaVersion = ManifestSchemaVersion,
                    TargetVersion = version,
                    TargetPath = VersionedLayoutStore.NormalizeActiveRelativePath(version),
                    AppCandidatePath = appCandidateRelativePath,
                    LauncherCandidatePath = launcherCandidateRelativePath,
                    LauncherSha256 = launcherPlan?.Entry.Sha256?.ToLowerInvariant(),
                    CreatedAtUtc = DateTime.UtcNow
                };
                VersionedLayoutStore.WritePending(dataRoot, pending);
                committed = true;

                if (!string.IsNullOrWhiteSpace(trashPath))
                    DeleteDirectoryIfExists(trashPath);

                LogHelper.WriteLogToFile(
                    $"IncrementalUpdate | 暂存安装完成: {manifest.Files.Count} 个文件，下载 {plan.DownloadCount} 个，复用 {plan.ReusedCount} 个");
                return true;
            }
            catch
            {
                if (!committed)
                {
                    if (targetWasCreated)
                        DeleteDirectoryIfExists(targetAppDirectory);
                    if (!string.IsNullOrWhiteSpace(trashPath) &&
                        Directory.Exists(trashPath) &&
                        !Directory.Exists(targetAppDirectory))
                    {
                        try
                        {
                            MoveDirectoryWithFallback(trashPath, targetAppDirectory);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile(
                                $"IncrementalUpdate | 回滚版本目录失败: {ex.Message}",
                                LogHelper.LogType.Error);
                        }
                    }
                }
                throw;
            }
            finally
            {
                DeleteDirectoryIfExists(stagingRoot);
            }
        }

        private static async Task<VersionedUpdateManifest> FetchManifestAsync(
            HttpClient client,
            string manifestUrl,
            string expectedVersion,
            string expectedBranch,
            string expectedArchitecture,
            string expectedRuntime,
            string expectedPackageName,
            CancellationToken cancellationToken)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ManifestTimeout);
            using var request = new HttpRequestMessage(HttpMethod.Get, manifestUrl);
            using var response = await client.SendAsync(
                request,
                HttpCompletionOption.ResponseHeadersRead,
                timeout.Token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LogHelper.WriteLogToFile(
                    $"IncrementalUpdate | 清单请求返回 HTTP {(int)response.StatusCode}: {manifestUrl}",
                    LogHelper.LogType.Info);
                return null;
            }
            if (response.Content.Headers.ContentLength.HasValue &&
                response.Content.Headers.ContentLength.Value > MaxManifestBytes)
            {
                throw new InvalidDataException("更新清单过大");
            }

            using Stream networkStream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            string contentEncoding = string.Join(
                ",",
                response.Content.Headers.ContentEncoding ?? Enumerable.Empty<string>());
            using Stream stream = contentEncoding.IndexOf("gzip", StringComparison.OrdinalIgnoreCase) >= 0
                ? new GZipStream(networkStream, CompressionMode.Decompress, leaveOpen: false)
                : contentEncoding.IndexOf("deflate", StringComparison.OrdinalIgnoreCase) >= 0
                    ? new DeflateStream(networkStream, CompressionMode.Decompress, leaveOpen: false)
                    : networkStream;
            using var memory = new MemoryStream();
            byte[] buffer = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
            {
                if (memory.Length + read > MaxManifestBytes)
                    throw new InvalidDataException("更新清单过大");
                memory.Write(buffer, 0, read);
            }

            string json = Encoding.UTF8.GetString(memory.ToArray());
            JObject root;
            try
            {
                root = JObject.Parse(json);
            }
            catch (JsonException)
            {
                return JsonConvert.DeserializeObject<VersionedUpdateManifest>(json);
            }

            int schemaVersion = root.Value<int?>("schemaVersion") ?? 0;
            if (schemaVersion == 2)
            {
                VersionedReleaseManifest release =
                    root.ToObject<VersionedReleaseManifest>();
                if (release == null || release.SchemaVersion != 2 ||
                    !string.Equals(
                        VersionedUpdateManifest.NormalizeVersion(release.Version),
                        VersionedUpdateManifest.NormalizeVersion(expectedVersion),
                        StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                return release.SelectPackage(
                    expectedVersion,
                    expectedBranch,
                    expectedArchitecture,
                    expectedRuntime,
                    expectedPackageName);
            }

            return JsonConvert.DeserializeObject<VersionedUpdateManifest>(json);
        }

        private static List<string> GetCandidateManifestUrls(UpdateDownloadCandidate candidate)
        {
            var urls = new List<string>();
            if (candidate != null && IsHttpUrl(candidate.ManifestUrl))
                urls.Add(candidate.ManifestUrl);
            string legacyManifestUrl = AutoUpdateHelper.BuildManifestUrlFromPackageUrl(candidate?.PackageUrl);
            if (IsHttpUrl(legacyManifestUrl) &&
                !urls.Any(existing => string.Equals(existing, legacyManifestUrl, StringComparison.OrdinalIgnoreCase)))
            {
                urls.Add(legacyManifestUrl);
            }
            return urls;
        }

        private static string GetExpectedPackageName(string packageUrl)
        {
            if (string.IsNullOrWhiteSpace(packageUrl)) return null;
            int queryIndex = packageUrl.IndexOf('?');
            string pathPart = queryIndex >= 0 ? packageUrl.Substring(0, queryIndex) : packageUrl;
            int slashIndex = pathPart.LastIndexOf('/');
            if (slashIndex < 0 || slashIndex + 1 >= pathPart.Length) return null;
            string fileName = pathPart.Substring(slashIndex + 1);
            try
            {
                fileName = Uri.UnescapeDataString(fileName);
            }
            catch
            {
            }
            return fileName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) ? fileName : null;
        }

        internal static async Task DownloadArchiveEntryAsync(
            HttpClient client,
            string packageUrl,
            VersionedUpdateFile entry,
            string destinationPath,
            Action<long> bytesDecoded,
            CancellationToken cancellationToken)
        {
            EnsureParentDirectory(destinationPath);
            if (entry.CompressedSize == 0)
            {
                using (File.Create(destinationPath)) { }
                return;
            }

            long rangeStart = entry.DataOffset;
            long rangeEnd = checked(entry.DataOffset + entry.CompressedSize - 1);
            Exception lastError = null;
            for (int attempt = 0; attempt <= MaxRangeRetriesPerFile; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                long reportedForAttempt = 0;
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(RangeRequestTimeout);
                    using var request = new HttpRequestMessage(HttpMethod.Get, packageUrl);
                    request.Headers.Range = new RangeHeaderValue(rangeStart, rangeEnd);
                    using var response = await client.SendAsync(
                        request,
                        HttpCompletionOption.ResponseHeadersRead,
                        timeout.Token).ConfigureAwait(false);
                    if (response.StatusCode == HttpStatusCode.OK)
                        throw new RangeNotSupportedException();
                    if (response.StatusCode != HttpStatusCode.PartialContent)
                    {
                        response.EnsureSuccessStatusCode();
                        throw new RangeNotSupportedException();
                    }

                    using Stream compressed = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                    using Stream decoded = entry.CompressionMethod == 8
                        ? new DeflateStream(compressed, CompressionMode.Decompress, leaveOpen: false)
                        : compressed;
                    using var output = new FileStream(
                        destinationPath,
                        FileMode.Create,
                        FileAccess.Write,
                        FileShare.None,
                        64 * 1024,
                        useAsync: true);

                    byte[] buffer = new byte[64 * 1024];
                    long total = 0;
                    int read;
                    while ((read = await decoded.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                    {
                        total += read;
                        if (total > entry.Size)
                            throw new InvalidDataException("ZIP 条目解压后大小超过清单声明");
                        await output.WriteAsync(buffer, 0, read, timeout.Token).ConfigureAwait(false);
                        reportedForAttempt += read;
                        bytesDecoded?.Invoke(read);
                    }

                    if (total != entry.Size)
                        throw new InvalidDataException($"ZIP 条目解压后大小不匹配: {total} != {entry.Size}");
                    return;
                }
                catch (RangeNotSupportedException)
                {
                    throw;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex) when (attempt < MaxRangeRetriesPerFile)
                {
                    lastError = ex;
                    if (reportedForAttempt > 0)
                        bytesDecoded?.Invoke(-reportedForAttempt);
                    try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
                    await Task.Delay(500 * (attempt + 1), cancellationToken).ConfigureAwait(false);
                }
            }

            if (lastError != null)
                throw lastError;
        }

        private static bool RunLayoutUpdateCommand(string[] args, out int exitCode)
        {
            exitCode = 1;
            string rootPath = null;
            string dataRootPath = null;
            string version = null;
            int oldProcessId = -1;
            bool isSilence = true;
            VersionedInstallState previousState = null;
            bool stateChanged = false;
            string appBackupPath = null;
            string targetAppDirectory = null;
            bool appReplaced = false;
            string launcherBackupPath = null;
            bool launcherWritten = false;
            bool launcherExistedBefore = false;
            bool processStarted = false;

            try
            {
                rootPath = AppPaths.FindArgumentValue(args, "--layout-root=");
                version = VersionedUpdateManifest.NormalizeVersion(
                    AppPaths.FindArgumentValue(args, "--target-version="));
                int.TryParse(AppPaths.FindArgumentValue(args, "--old-process-id="), out oldProcessId);
                bool.TryParse(AppPaths.FindArgumentValue(args, "--is-silence="), out isSilence);

                if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
                    throw new InvalidOperationException("更新事务缺少有效的安装根目录");
                rootPath = AppPaths.NormalizeDirectory(rootPath);
                dataRootPath = AppPaths.FindArgumentValue(args, AppPaths.DataRootArgumentPrefix);
                dataRootPath = string.IsNullOrWhiteSpace(dataRootPath)
                    ? AppPaths.GetDataDirectory(rootPath)
                    : AppPaths.NormalizeDirectory(dataRootPath);
                App.InstallRootPath = rootPath;
                App.RootPath = dataRootPath;

                if (!AppPaths.IsSafeVersionName(version))
                    throw new InvalidOperationException("更新事务版本号无效");

                targetAppDirectory = AppPaths.GetVersionedAppDirectory(rootPath, version);
                string targetEntryPoint = AppPaths.GetVersionedEntryPoint(rootPath, version);

                LogHelper.WriteLogToFile(
                    $"LayoutUpdate | 开始切换版本 {version}，等待旧进程 {oldProcessId} 退出");
                WaitForOldProcess(oldProcessId);

                using UpdateInstallGate layoutGate = UpdateInstallGate.TryAcquire(
                    dataRootPath,
                    TimeSpan.FromSeconds(10));
                if (layoutGate == null)
                {
                    throw new InvalidOperationException("另一个更新事务正在进行");
                }

                var pending = VersionedLayoutStore.ReadPending(dataRootPath);
                if (pending != null &&
                    !string.Equals(
                        VersionedUpdateManifest.NormalizeVersion(pending.TargetVersion),
                        version,
                        StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidOperationException("待处理更新事务与目标版本不一致");
                }

                string appCandidateDirectory = ResolveTransactionPath(dataRootPath, pending?.AppCandidatePath);
                if (appCandidateDirectory != null)
                {
                    if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                            appCandidateDirectory,
                            version,
                            out _,
                            out _,
                            out string candidateError))
                    {
                        throw new FileNotFoundException(
                            "待替换的同版本修复目录不完整: " + candidateError);
                    }
                }
                else if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                             targetAppDirectory,
                             version,
                             out _,
                             out _,
                             out string targetError))
                {
                    throw new FileNotFoundException("待切换版本目录不完整: " + targetError);
                }

                if (appCandidateDirectory != null)
                {
                    string trashRoot = AppPaths.GetUpdateTrashDirectory(dataRootPath);
                    Directory.CreateDirectory(trashRoot);
                    if (Directory.Exists(targetAppDirectory))
                    {
                        appBackupPath = Path.Combine(trashRoot, $"repair-backup-{version}-{Guid.NewGuid():N}");
                        MoveDirectoryWithRetry(targetAppDirectory, appBackupPath);
                    }
                    // 当前交接进程本身运行于 appCandidateDirectory 内，因此采用复制而非移动，
                    // 后续由 --final-app 启动后的 CleanupTemporaryUpdateData 清理 payload。
                    appReplaced = true;
                    CopyDirectoryOverwrite(appCandidateDirectory, targetAppDirectory);
                    if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                            targetAppDirectory,
                            version,
                            out _,
                            out _,
                            out string replacedError))
                    {
                        throw new InvalidDataException(
                            "同版本修复替换后的目录不完整: " + replacedError);
                    }
                }

                previousState = VersionedLayoutStore.ReadState(dataRootPath);
                string previousVersion = previousState?.ActiveVersion;
                if (string.Equals(previousVersion, version, StringComparison.OrdinalIgnoreCase))
                    previousVersion = previousState?.PreviousVersion;

                var newState = new VersionedInstallState
                {
                    SchemaVersion = ManifestSchemaVersion,
                    ActiveVersion = version,
                    ActivePath = VersionedLayoutStore.NormalizeActiveRelativePath(version),
                    PreviousVersion = previousVersion,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                VersionedLayoutStore.WriteState(dataRootPath, newState);
                stateChanged = true;

                string candidatePath = ResolveTransactionPath(dataRootPath, pending?.LauncherCandidatePath);
                string expectedLauncherHash = pending?.LauncherSha256;
                string currentLauncherPath = AppPaths.GetLauncherPath(rootPath);
                launcherExistedBefore = File.Exists(currentLauncherPath);
                if (candidatePath != null && File.Exists(candidatePath))
                {
                    if (!VersionedUpdateManifest.IsSha256(expectedLauncherHash) ||
                        !VersionedUpdatePlan.FileMatchesSha256(candidatePath, expectedLauncherHash))
                    {
                        throw new InvalidDataException("启动器候选文件 SHA-256 校验失败");
                    }

                    if (!VersionedUpdatePlan.FileMatchesSha256(currentLauncherPath, expectedLauncherHash))
                    {
                        launcherBackupPath = ReplaceLauncherAtomically(
                            dataRootPath,
                            rootPath,
                            currentLauncherPath,
                            candidatePath,
                            expectedLauncherHash);
                        launcherWritten = true;
                    }
                }
                else if (VersionedUpdateManifest.IsSha256(expectedLauncherHash) &&
                         !VersionedUpdatePlan.FileMatchesSha256(currentLauncherPath, expectedLauncherHash))
                {
                    LogHelper.WriteLogToFile(
                        "LayoutUpdate | 根启动器与清单不一致，但本事务没有启动器候选；将直接启动版本入口",
                        LogHelper.LogType.Warning);
                }

                string markerPath = Path.Combine(rootPath, "update_in_progress.tmp");
                File.WriteAllText(markerPath, Environment.ProcessId.ToString(), Encoding.UTF8);

                bool launchedViaLauncher = false;
                if (File.Exists(currentLauncherPath))
                {
                    try
                    {
                        var launcherStartInfo = new ProcessStartInfo(currentLauncherPath)
                        {
                            WorkingDirectory = rootPath,
                            UseShellExecute = false,
                            CreateNoWindow = false
                        };
                        launcherStartInfo.ArgumentList.Add("--final-app");
                        launcherStartInfo.ArgumentList.Add("--skip-mutex-check");
                        Process.Start(launcherStartInfo);
                        processStarted = true;
                        launchedViaLauncher = true;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"LayoutUpdate | 通过根启动器重启失败，回退直接启动版本入口: {ex.Message}",
                            LogHelper.LogType.Warning);
                    }
                }

                if (!launchedViaLauncher)
                {
                    var appStartInfo = new ProcessStartInfo(targetEntryPoint)
                    {
                        WorkingDirectory = rootPath,
                        UseShellExecute = false,
                        CreateNoWindow = false
                    };
                    appStartInfo.ArgumentList.Add($"{AppPaths.DataRootArgumentPrefix}{dataRootPath}");
                    appStartInfo.ArgumentList.Add($"{AppPaths.InstallRootArgumentPrefix}{rootPath}");
                    appStartInfo.ArgumentList.Add("--final-app");
                    appStartInfo.ArgumentList.Add("--skip-mutex-check");
                    Process.Start(appStartInfo);
                    processStarted = true;
                }

                VersionedLayoutStore.DeletePending(dataRootPath);
                DeleteDownloadStatusFiles(dataRootPath);
                LogHelper.WriteLogToFile(
                    $"LayoutUpdate | 已切换到 {version}（launcher={launchedViaLauncher}，silent={isSilence}）");
                exitCode = 0;
                return true;
            }
            catch (Exception ex)
            {
                try
                {
                    LogHelper.WriteLogToFile(
                        $"LayoutUpdate | 版本切换失败: {ex}",
                        LogHelper.LogType.Error);
                    if (!processStarted && stateChanged && previousState == null && !string.IsNullOrWhiteSpace(dataRootPath))
                    {
                        string statePath = AppPaths.GetStateFilePath(dataRootPath);
                        if (File.Exists(statePath)) File.Delete(statePath);
                    }
                    else if (!processStarted && stateChanged && previousState != null && !string.IsNullOrWhiteSpace(dataRootPath))
                    {
                        VersionedLayoutStore.WriteState(dataRootPath, previousState);
                    }
                    if (!processStarted && appReplaced && !string.IsNullOrWhiteSpace(targetAppDirectory))
                    {
                        DeleteDirectoryIfExists(targetAppDirectory);
                        if (!string.IsNullOrWhiteSpace(appBackupPath) && Directory.Exists(appBackupPath))
                        {
                            MoveDirectoryWithFallback(appBackupPath, targetAppDirectory);
                        }
                    }
                    else if (!processStarted && !string.IsNullOrWhiteSpace(appBackupPath) &&
                             Directory.Exists(appBackupPath) &&
                             !string.IsNullOrWhiteSpace(targetAppDirectory) &&
                             !Directory.Exists(targetAppDirectory))
                    {
                        MoveDirectoryWithFallback(appBackupPath, targetAppDirectory);
                    }
                    if (!processStarted && launcherWritten && !string.IsNullOrWhiteSpace(rootPath))
                    {
                        string launcherPath = AppPaths.GetLauncherPath(rootPath);
                        if (!string.IsNullOrWhiteSpace(launcherBackupPath) && File.Exists(launcherBackupPath))
                        {
                            File.Copy(launcherBackupPath, launcherPath, overwrite: true);
                        }
                        else if (!launcherExistedBefore && File.Exists(launcherPath))
                        {
                            File.Delete(launcherPath);
                        }
                    }
                }
                catch
                {
                }
                return true;
            }
        }

        private static void WaitForOldProcess(int oldProcessId)
        {
            if (oldProcessId <= 0 || oldProcessId == Environment.ProcessId) return;
            try
            {
                using Process process = Process.GetProcessById(oldProcessId);
                if (process.WaitForExit(60000)) return;
                LogHelper.WriteLogToFile(
                    $"LayoutUpdate | 等待旧进程 {oldProcessId} 超时，尝试结束进程树",
                    LogHelper.LogType.Warning);
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
            }
            catch (ArgumentException)
            {
            }
        }

        private static string ResolveTransactionPath(string dataRootPath, string relativeOrAbsolute)
        {
            if (string.IsNullOrWhiteSpace(relativeOrAbsolute)) return null;
            string candidate = Path.IsPathRooted(relativeOrAbsolute)
                ? Path.GetFullPath(relativeOrAbsolute)
                : Path.GetFullPath(Path.Combine(dataRootPath, relativeOrAbsolute.Replace('/', Path.DirectorySeparatorChar)));
            if (!AppPaths.IsPathWithin(AppPaths.GetUpdateDirectory(dataRootPath), candidate))
                throw new InvalidDataException("更新事务引用了安装根目录之外的文件");
            return candidate;
        }

        private static string ReplaceLauncherAtomically(
            string dataRootPath,
            string rootPath,
            string launcherPath,
            string candidatePath,
            string expectedSha256)
        {
            string updateDirectory = AppPaths.GetUpdateDirectory(dataRootPath);
            Directory.CreateDirectory(updateDirectory);
            string tempPath = Path.Combine(updateDirectory, $"launcher.{Guid.NewGuid():N}.new");
            string backupPath = Path.Combine(updateDirectory, "launcher.previous.exe");
            File.Copy(candidatePath, tempPath, overwrite: true);
            try
            {
                if (File.Exists(backupPath)) File.Delete(backupPath);
                if (File.Exists(launcherPath))
                {
                    try
                    {
                        File.Replace(tempPath, launcherPath, backupPath, ignoreMetadataErrors: true);
                    }
                    catch
                    {
                        File.Copy(tempPath, launcherPath, overwrite: true);
                        File.Delete(tempPath);
                        File.Copy(launcherPath, backupPath, overwrite: true);
                    }
                }
                else
                {
                    File.Move(tempPath, launcherPath);
                }

                if (!VersionedUpdatePlan.FileMatchesSha256(launcherPath, expectedSha256))
                    throw new InvalidDataException("替换后的根启动器 SHA-256 校验失败");
                return backupPath;
            }
            catch
            {
                try
                {
                    if (File.Exists(tempPath)) File.Delete(tempPath);
                }
                catch
                {
                }
                throw;
            }
        }

        private static void LinkOrCopyExisting(string sourcePath, string destinationPath)
        {
            if (!File.Exists(sourcePath))
                throw new FileNotFoundException("本地复用文件不存在", sourcePath);
            EnsureParentDirectory(destinationPath);
            if (File.Exists(destinationPath)) File.Delete(destinationPath);

            try
            {
                if (CreateHardLinkW(destinationPath, sourcePath, IntPtr.Zero))
                    return;
            }
            catch
            {
            }

            File.Copy(sourcePath, destinationPath, overwrite: true);
        }

        private static void EnsureParentDirectory(string filePath)
        {
            string directory = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrWhiteSpace(directory))
                Directory.CreateDirectory(directory);
        }

        private static bool IsHttpUrl(string url)
        {
            return Uri.TryCreate(url, UriKind.Absolute, out Uri uri) &&
                   (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
        }

        private static void DeleteDownloadStatusFiles(string rootPath)
        {
            try
            {
                string cacheDirectory = AppPaths.GetUpdateCacheDirectory(rootPath);
                if (!Directory.Exists(cacheDirectory)) return;
                foreach (string file in Directory.GetFiles(cacheDirectory, "DownloadV*Status.txt"))
                {
                    try { File.Delete(file); } catch { }
                }
                foreach (string file in Directory.GetFiles(cacheDirectory, "DownloadV*PackageName.txt"))
                {
                    try { File.Delete(file); } catch { }
                }
            }
            catch
            {
            }
        }

        private static void RestorePendingAfterFailedLaunch(
            string dataRoot,
            VersionedPendingTransaction previousPending)
        {
            if (string.IsNullOrWhiteSpace(dataRoot)) return;
            try
            {
                if (previousPending == null)
                    VersionedLayoutStore.DeletePending(dataRoot);
                else
                    VersionedLayoutStore.WritePending(dataRoot, previousPending);
            }
            catch
            {
            }
        }

        private static void DeleteDirectoryIfExists(string path)
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
                    Directory.Delete(path, recursive: true);
            }
            catch
            {
            }
        }

        private static void MoveDirectoryWithFallback(string sourceDirectory, string destinationDirectory)
        {
            string sourceRoot = Path.GetPathRoot(Path.GetFullPath(sourceDirectory));
            string destinationRoot = Path.GetPathRoot(Path.GetFullPath(destinationDirectory));
            if (string.Equals(sourceRoot, destinationRoot, StringComparison.OrdinalIgnoreCase))
            {
                Directory.Move(sourceDirectory, destinationDirectory);
                return;
            }

            CopyDirectoryOverwrite(sourceDirectory, destinationDirectory);
            DeleteDirectoryIfExists(sourceDirectory);
        }

        private static void MoveDirectoryWithRetry(string sourceDirectory, string destinationDirectory, int maxAttempts = 5)
        {
            Exception lastError = null;
            for (int attempt = 0; attempt < maxAttempts; attempt++)
            {
                try
                {
                    MoveDirectoryWithFallback(sourceDirectory, destinationDirectory);
                    return;
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    lastError = ex;
                    if (attempt + 1 < maxAttempts)
                        Thread.Sleep(300 * (attempt + 1));
                }
            }
            if (lastError != null)
                throw lastError;
        }

        private static void CopyDirectoryOverwrite(string sourceDirectory, string destinationDirectory)
        {
            Directory.CreateDirectory(destinationDirectory);
            foreach (string directory in Directory.EnumerateDirectories(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(sourceDirectory, directory);
                Directory.CreateDirectory(Path.Combine(destinationDirectory, relative));
            }
            foreach (string sourceFile in Directory.EnumerateFiles(sourceDirectory, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(sourceDirectory, sourceFile);
                string targetFile = Path.Combine(destinationDirectory, relative);
                EnsureParentDirectory(targetFile);
                File.Copy(sourceFile, targetFile, overwrite: true);
            }
        }

        private sealed class RangeNotSupportedException : Exception
        {
        }
    }
}
