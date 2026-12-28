using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace InkCanvas.Launcher
{
    internal static partial class Program
    {
        private const string LauncherFileName = "InkCanvasForClass.exe";
        private const string DataDirectoryName = "data";
        private const string UpdateDirectoryName = "Update";
        private const string VersionedAppDirectoryPrefix = "app-";
        private const string LegacyAppDirectoryName = "app";
        private const string DataRootPrefix = "--data-root=";
        private const string InstallRootPrefix = "--install-root=";
        private const string TargetPathPrefix = "--target-path=";
        private const string UiaHelperSwitch = "--enable-uia-topmost-helper";
        private const string BootstrapRelativePath = "runtimes/_icc_bootstrap";
        private const uint MbIconError = 0x00000010;

        private static readonly string[] LegacyPersistentDirectories =
        {
            "Configs",
            "Plugins",
            "PluginPackages",
            "PluginConfigs",
            "PluginMarketCache",
            "PluginLogs",
            "Logs",
            "Crashes",
            "Saves",
            "Backups",
            "FloatingBarThemes",
            "Automations",
            "Fonts",
            "ShortcutIcons",
            "pictures",
            UpdateDirectoryName
        };

        private static readonly string[] LegacyPersistentFiles =
        {
            "Names.txt",
            "Replace.txt",
            "device_id.dat",
            "usage_stats.enc",
            "startup-count",
            "toolbar_motion_trace.flag",
            "calibration.json",
            "StartupPathAcknowledgements.txt",
            "Log.txt"
        };

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [STAThread]
        private static int Main(string[] args)
        {
            string installRoot = NormalizeDirectory(AppContext.BaseDirectory);
            string dataRoot = Path.Combine(installRoot, DataDirectoryName);
            if (TryHandleElevatedRuntimeInstall(args, out int runtimeInstallExitCode))
                return runtimeInstallExitCode;
            try
            {
                bool updateMode = HasSwitch(args, "--update-mode");
                bool waitForChild = HasSwitch(args, UiaHelperSwitch);
                string bootstrapRoot = Path.Combine(installRoot, BootstrapRelativePath);
                string migratedVersion = null;
                string effectiveInstallRoot = installRoot;
                string effectiveDataRoot = dataRoot;

                if (updateMode)
                {
                    string targetPath = GetArgumentValue(args, TargetPathPrefix);
                    if (!string.IsNullOrWhiteSpace(targetPath) && Directory.Exists(targetPath))
                    {
                        effectiveInstallRoot = NormalizeDirectory(targetPath);
                        effectiveDataRoot = Path.Combine(effectiveInstallRoot, DataDirectoryName);
                    }
                }
                else
                {
                    Directory.CreateDirectory(dataRoot);
                    migratedVersion = MigrateOneTimeLayouts(installRoot, dataRoot, bootstrapRoot);
                }
                string packageVersion = updateMode ? null : ReadPackageVersion(dataRoot);

                string entryPoint = ResolveEntryPoint(
                    installRoot,
                    dataRoot,
                    bootstrapRoot,
                    updateMode,
                    IsSafeVersion(packageVersion) ? packageVersion : migratedVersion,
                    out string activeVersion);
                if (string.IsNullOrWhiteSpace(entryPoint) || !File.Exists(entryPoint))
                    throw new FileNotFoundException(
                        "未找到可启动的程序版本。请确认根目录存在 app-<版本> 文件夹。",
                        Path.Combine(installRoot, VersionedAppDirectoryPrefix));

                if (!updateMode && !string.IsNullOrWhiteSpace(activeVersion))
                    EnsureState(installRoot, dataRoot, activeVersion);
                if (!updateMode)
                    TryDeleteFile(Path.Combine(dataRoot, UpdateDirectoryName, "package-version.txt"));

                EnsureRuntimeAvailable(
                    effectiveInstallRoot,
                    args,
                    out string privateRuntimeRoot,
                    out string[] forwardedArgs);

                var startInfo = new ProcessStartInfo(entryPoint)
                {
                    WorkingDirectory = effectiveInstallRoot,
                    UseShellExecute = false,
                    CreateNoWindow = false
                };
                ApplyRuntimeEnvironment(startInfo, privateRuntimeRoot);

                if (!HasPrefix(args, DataRootPrefix))
                    startInfo.ArgumentList.Add(DataRootPrefix + effectiveDataRoot);
                if (!HasPrefix(args, InstallRootPrefix))
                    startInfo.ArgumentList.Add(InstallRootPrefix + effectiveInstallRoot);
                foreach (string arg in forwardedArgs)
                    startInfo.ArgumentList.Add(arg);

                using Process child = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("无法启动主程序进程");
                if (waitForChild)
                {
                    child.WaitForExit();
                    return child.ExitCode;
                }
                return 0;
            }
            catch (Exception ex)
            {
                TryWriteLog(dataRoot, ex);
                MessageBoxW(IntPtr.Zero, ex.Message, "InkCanvasForClass", MbIconError);
                return 1;
            }
        }

        private static string ResolveEntryPoint(
            string installRoot,
            string dataRoot,
            string bootstrapRoot,
            bool updateMode,
            string preferredVersion,
            out string activeVersion)
        {
            activeVersion = null;
            string bootstrapEntry = FindNewestAppEntryPoint(
                bootstrapRoot,
                out string bootstrapVersion);

            if (updateMode)
            {
                activeVersion = bootstrapVersion;
                return bootstrapEntry;
            }

            if (IsSafeVersion(preferredVersion))
            {
                string preferredEntry = GetAppEntryPoint(installRoot, preferredVersion);
                if (IsCompleteAppDirectory(
                        Path.GetDirectoryName(preferredEntry),
                        preferredVersion,
                        out _))
                {
                    activeVersion = preferredVersion;
                    return preferredEntry;
                }
            }

            string stateVersion = ReadStateActiveVersion(dataRoot);
            if (IsSafeVersion(stateVersion))
            {
                string stateEntry = GetAppEntryPoint(installRoot, stateVersion);
                if (IsCompleteAppDirectory(
                        Path.GetDirectoryName(stateEntry),
                        stateVersion,
                        out _))
                {
                    activeVersion = stateVersion;
                    return stateEntry;
                }
            }

            string installedEntry = FindNewestAppEntryPoint(installRoot, out string installedVersion);
            if (!string.IsNullOrWhiteSpace(installedEntry))
            {
                activeVersion = installedVersion;
                return installedEntry;
            }

            activeVersion = bootstrapVersion;
            return bootstrapEntry;
        }

        private static string MigrateOneTimeLayouts(
            string installRoot,
            string dataRoot,
            string bootstrapRoot)
        {
            string migratedVersion = null;
            try
            {
                migratedVersion = MoveBootstrapApps(installRoot, bootstrapRoot);
                string legacyRootVersion = MoveLegacyRootAppDirectory(installRoot);
                migratedVersion = PickHigherVersion(migratedVersion, legacyRootVersion);
                CleanupLegacyRootRuntimeFiles(installRoot, dataRoot, bootstrapRoot);
                MoveLegacyPersistentData(installRoot, dataRoot);
                TryDeleteDirectory(bootstrapRoot);
                TryDeleteIfEmpty(Path.Combine(installRoot, "runtimes"));
            }
            catch (Exception ex)
            {
                TryWriteLog(dataRoot, ex);
            }
            return migratedVersion;
        }

        private static string MoveLegacyRootAppDirectory(string installRoot)
        {
            string legacyAppRoot = Path.Combine(installRoot, LegacyAppDirectoryName);
            if (!Directory.Exists(legacyAppRoot)) return null;

            string migratedVersion = null;
            try
            {
                foreach (string versionDirectory in Directory.GetDirectories(legacyAppRoot))
                {
                    string version = Path.GetFileName(versionDirectory);
                    if (!IsSafeVersion(version)) continue;
                    if (MoveVersionDirectory(
                            versionDirectory,
                            installRoot,
                            VersionedAppDirectoryPrefix + version))
                    {
                        migratedVersion = PickHigherVersion(migratedVersion, version);
                    }
                }
                TryDeleteIfEmpty(legacyAppRoot);
            }
            catch (Exception ex)
            {
                TryWriteLog(Path.Combine(installRoot, DataDirectoryName), ex);
            }
            return migratedVersion;
        }

        private static string MoveBootstrapApps(string installRoot, string bootstrapRoot)
        {
            if (!Directory.Exists(bootstrapRoot)) return null;
            string migratedVersion = null;

            foreach (string sourceDirectory in Directory.GetDirectories(bootstrapRoot))
            {
                string directoryName = Path.GetFileName(sourceDirectory);
                if (IsVersionedAppDirectoryName(directoryName))
                {
                    if (MoveVersionDirectory(sourceDirectory, installRoot, directoryName))
                    {
                        string version = directoryName.Substring(VersionedAppDirectoryPrefix.Length);
                        migratedVersion = PickHigherVersion(migratedVersion, version);
                    }
                    continue;
                }

                // Compatibility with the earlier bootstrap/app/<version>/ transport layout.
                if (string.Equals(directoryName, LegacyAppDirectoryName, StringComparison.OrdinalIgnoreCase))
                {
                    foreach (string legacyVersionDirectory in Directory.GetDirectories(sourceDirectory))
                    {
                        string version = Path.GetFileName(legacyVersionDirectory);
                        if (!IsSafeVersion(version)) continue;
                        if (MoveVersionDirectory(
                                legacyVersionDirectory,
                                installRoot,
                                VersionedAppDirectoryPrefix + version))
                        {
                            migratedVersion = PickHigherVersion(migratedVersion, version);
                        }
                    }
                }
            }

            return migratedVersion;
        }

        private static bool MoveVersionDirectory(
            string sourceDirectory,
            string installRoot,
            string destinationDirectoryName)
        {
            string sourceEntry = Path.Combine(sourceDirectory, LauncherFileName);
            if (!File.Exists(sourceEntry)) return false;
            string expectedVersion = destinationDirectoryName.StartsWith(
                VersionedAppDirectoryPrefix,
                StringComparison.OrdinalIgnoreCase)
                ? destinationDirectoryName.Substring(VersionedAppDirectoryPrefix.Length)
                : null;
            if (!IsCompleteAppDirectory(sourceDirectory, expectedVersion, out _))
                return false;

            string targetDirectory = Path.Combine(installRoot, destinationDirectoryName);
            string backupDirectory = null;
            if (Directory.Exists(targetDirectory))
            {
                backupDirectory = Path.Combine(
                    installRoot,
                    $".{destinationDirectoryName}.bak-{Guid.NewGuid():N}");
                Directory.Move(targetDirectory, backupDirectory);
            }

            try
            {
                Directory.Move(sourceDirectory, targetDirectory);
                if (!string.IsNullOrWhiteSpace(backupDirectory))
                    TryDeleteDirectory(backupDirectory);
                return true;
            }
            catch
            {
                if (!string.IsNullOrWhiteSpace(backupDirectory) &&
                    Directory.Exists(backupDirectory) &&
                    !Directory.Exists(targetDirectory))
                {
                    try { Directory.Move(backupDirectory, targetDirectory); } catch { }
                }
                throw;
            }
        }

        private static void CleanupLegacyRootRuntimeFiles(
            string installRoot,
            string dataRoot,
            string bootstrapRoot)
        {
            var listPaths = new List<string>
            {
                Path.Combine(dataRoot, UpdateDirectoryName, "legacy-runtime-files.txt"),
                Path.Combine(bootstrapRoot, "runtime-files.txt")
            };
            var existingListPaths = listPaths.Where(File.Exists).ToList();
            if (existingListPaths.Count == 0) return;

            var filesToDelete = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string listPath in existingListPaths)
            {
                foreach (string rawLine in File.ReadAllLines(listPath, Encoding.UTF8))
                {
                    string relative = rawLine?.Trim();
                    if (string.IsNullOrWhiteSpace(relative) ||
                        string.Equals(relative, LauncherFileName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    filesToDelete.Add(relative);
                }
            }

            foreach (string relative in filesToDelete)
            {
                string candidate = Path.GetFullPath(
                    Path.Combine(installRoot, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsWithin(installRoot, candidate) || !File.Exists(candidate)) continue;
                try { File.Delete(candidate); } catch { }

                string parent = Path.GetDirectoryName(candidate);
                while (!string.IsNullOrWhiteSpace(parent) &&
                       !string.Equals(parent, installRoot, StringComparison.OrdinalIgnoreCase) &&
                       IsWithin(installRoot, parent))
                {
                    if (!TryDeleteIfEmpty(parent)) break;
                    parent = Path.GetDirectoryName(parent);
                }
            }

            foreach (string listPath in existingListPaths)
            {
                try { File.Delete(listPath); } catch { }
            }
        }

        private static void MoveLegacyPersistentData(string installRoot, string dataRoot)
        {
            Directory.CreateDirectory(dataRoot);
            foreach (string directoryName in LegacyPersistentDirectories)
            {
                string source = Path.Combine(installRoot, directoryName);
                if (!Directory.Exists(source)) continue;
                string destination = Path.Combine(dataRoot, directoryName);
                try
                {
                    if (!Directory.Exists(destination))
                    {
                        try
                        {
                            Directory.Move(source, destination);
                            continue;
                        }
                        catch (Exception moveEx) when (moveEx is IOException || moveEx is UnauthorizedAccessException)
                        {
                            // 若目录中仅个别文件被短暂占用导致整目录 Directory.Move 失败，
                            // 回退为逐文件合并搬迁，尽量把其余未占用文件先迁移到 data\，避免阻断后续所有项。
                            TryWriteLog(dataRoot, moveEx);
                        }
                    }

                    MergeDirectory(source, destination, dataRoot, directoryName);
                }
                catch (Exception ex)
                {
                    TryWriteLog(dataRoot, ex);
                }
            }

            foreach (string fileName in LegacyPersistentFiles)
            {
                string source = Path.Combine(installRoot, fileName);
                if (!File.Exists(source)) continue;
                string destination = Path.Combine(dataRoot, fileName);
                try
                {
                    MoveOrPreserveConflict(source, destination, dataRoot, fileName);
                }
                catch (Exception ex)
                {
                    TryWriteLog(dataRoot, ex);
                }
            }
        }

        private static void MergeDirectory(
            string sourceDirectory,
            string destinationDirectory,
            string dataRoot,
            string relativePath)
        {
            Directory.CreateDirectory(destinationDirectory);
            foreach (string sourceFile in Directory.GetFiles(sourceDirectory))
            {
                string fileName = Path.GetFileName(sourceFile);
                string destinationFile = Path.Combine(destinationDirectory, fileName);
                string relativeFile = Path.Combine(relativePath, fileName);
                try
                {
                    MoveOrPreserveConflict(sourceFile, destinationFile, dataRoot, relativeFile);
                }
                catch (Exception ex)
                {
                    TryWriteLog(dataRoot, ex);
                }
            }

            foreach (string sourceSubDirectory in Directory.GetDirectories(sourceDirectory))
            {
                string directoryName = Path.GetFileName(sourceSubDirectory);
                try
                {
                    MergeDirectory(
                        sourceSubDirectory,
                        Path.Combine(destinationDirectory, directoryName),
                        dataRoot,
                        Path.Combine(relativePath, directoryName));
                }
                catch (Exception ex)
                {
                    TryWriteLog(dataRoot, ex);
                }
            }

            // 仅在源目录已完全迁空时删除，避免个别文件被锁未迁出时被递归误删。
            TryDeleteIfEmpty(sourceDirectory);
        }

        private static void MoveOrPreserveConflict(
            string sourcePath,
            string destinationPath,
            string dataRoot,
            string relativePath)
        {
            if (!File.Exists(destinationPath))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(destinationPath));
                File.Move(sourcePath, destinationPath);
                return;
            }

            string conflictPath = Path.Combine(
                dataRoot,
                UpdateDirectoryName,
                "legacy-conflicts",
                DateTime.Now.ToString("yyyyMMdd-HHmmss"),
                relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(conflictPath));
            if (File.Exists(conflictPath)) File.Delete(conflictPath);
            File.Move(sourcePath, conflictPath);
        }

        private static string FindNewestAppEntryPoint(string baseDirectory, out string version)
        {
            version = null;
            try
            {
                if (!Directory.Exists(baseDirectory)) return null;
                var candidates = Directory.GetDirectories(baseDirectory)
                    .Where(path => IsVersionedAppDirectoryName(Path.GetFileName(path)))
                    .Select(path => new
                    {
                        Path = path,
                        Version = Path.GetFileName(path).Substring(VersionedAppDirectoryPrefix.Length),
                        EntryPoint = Path.Combine(path, LauncherFileName)
                    })
                    .Where(item => IsCompleteAppDirectory(item.Path, item.Version, out _))
                    .OrderByDescending(item => ParseVersion(item.Version))
                    .ThenByDescending(item => item.Version, StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (candidates.Count == 0) return null;
                version = candidates[0].Version;
                return candidates[0].EntryPoint;
            }
            catch
            {
                return null;
            }
        }

        private static string ReadStateActiveVersion(string dataRoot)
        {
            try
            {
                string path = Path.Combine(dataRoot, UpdateDirectoryName, "state.json");
                if (!File.Exists(path)) return null;
                using var document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                if (document.RootElement.TryGetProperty("activeVersion", out var activeVersion))
                    return activeVersion.GetString();
            }
            catch
            {
            }
            return null;
        }

        private static string ReadPackageVersion(string dataRoot)
        {
            try
            {
                string path = Path.Combine(dataRoot, UpdateDirectoryName, "package-version.txt");
                return File.Exists(path) ? File.ReadAllText(path, Encoding.UTF8).Trim() : null;
            }
            catch
            {
                return null;
            }
        }

        private static void EnsureState(string installRoot, string dataRoot, string activeVersion)
        {
            try
            {
                string updateDirectory = Path.Combine(dataRoot, UpdateDirectoryName);
                string statePath = Path.Combine(updateDirectory, "state.json");
                string existingVersion = ReadStateActiveVersion(dataRoot);
                if (string.Equals(existingVersion, activeVersion, StringComparison.OrdinalIgnoreCase))
                    return;

                Directory.CreateDirectory(updateDirectory);
                var state = new LauncherState
                {
                    SchemaVersion = 1,
                    ActiveVersion = activeVersion,
                    ActivePath = $"{VersionedAppDirectoryPrefix}{activeVersion}/{LauncherFileName}",
                    PreviousVersion = IsSafeVersion(existingVersion) ? existingVersion : null,
                    UpdatedAtUtc = DateTime.UtcNow
                };
                string json = JsonSerializer.Serialize(state, LauncherJsonContext.Default.LauncherState);
                string tempPath = statePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(tempPath, json, new UTF8Encoding(false));
                if (File.Exists(statePath))
                {
                    try
                    {
                        File.Replace(tempPath, statePath, null, ignoreMetadataErrors: true);
                        return;
                    }
                    catch
                    {
                        File.Copy(tempPath, statePath, overwrite: true);
                        File.Delete(tempPath);
                        return;
                    }
                }
                File.Move(tempPath, statePath);
            }
            catch (Exception ex)
            {
                TryWriteLog(dataRoot, ex);
            }
        }

        private static string GetAppEntryPoint(string installRoot, string version)
        {
            return Path.Combine(
                installRoot,
                VersionedAppDirectoryPrefix + version,
                LauncherFileName);
        }

        private static bool IsCompleteAppDirectory(
            string directory,
            string expectedVersion,
            out string reason)
        {
            reason = null;
            try
            {
                if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
                {
                    reason = "directory-missing";
                    return false;
                }

                string[] requiredFiles =
                {
                    LauncherFileName,
                    "InkCanvasForClass.dll",
                    "InkCanvasForClass.runtimeconfig.json",
                    "InkCanvasForClass.deps.json"
                };
                foreach (string fileName in requiredFiles)
                {
                    if (!File.Exists(Path.Combine(directory, fileName)))
                    {
                        reason = "missing-" + fileName;
                        return false;
                    }
                }

                if (!string.IsNullOrWhiteSpace(expectedVersion))
                {
                    string appDllPath = Path.Combine(directory, "InkCanvasForClass.dll");
                    string productVersion = FileVersionInfo.GetVersionInfo(appDllPath)?.ProductVersion;
                    if (string.IsNullOrWhiteSpace(productVersion) &&
                        Path.IsPathFullyQualified(appDllPath) &&
                        !appDllPath.StartsWith(@"\\?\", StringComparison.Ordinal))
                    {
                        try
                        {
                            productVersion = FileVersionInfo.GetVersionInfo(
                                @"\\?\" + appDllPath)?.ProductVersion;
                        }
                        catch
                        {
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(productVersion))
                    {
                        string releaseTag = ReadReleaseTagFromProductVersion(productVersion);
                        if (!string.Equals(releaseTag, expectedVersion, StringComparison.OrdinalIgnoreCase))
                        {
                            reason = "metadata-mismatch:" + releaseTag;
                            return false;
                        }
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                reason = ex.Message;
                return false;
            }
        }

        private static string ReadReleaseTagFromProductVersion(string productVersion)
        {
            string raw = (productVersion ?? string.Empty).Trim();
            int plusIndex = raw.IndexOf('+');
            if (plusIndex >= 0)
                return raw.Substring(0, plusIndex).Trim();

            int dotIndex = raw.LastIndexOf('.');
            if (dotIndex > 0 && dotIndex + 1 < raw.Length)
            {
                string suffix = raw.Substring(dotIndex + 1).Trim();
                bool looksLikeCommit = suffix.Length >= 7 &&
                    suffix.All(c => (c >= '0' && c <= '9') ||
                                    (c >= 'a' && c <= 'f') ||
                                    (c >= 'A' && c <= 'F'));
                if (looksLikeCommit)
                {
                    string prefix = raw.Substring(0, dotIndex).Trim();
                    int dashIndex = prefix.IndexOf('-');
                    string numericPart = dashIndex >= 0
                        ? prefix.Substring(0, dashIndex)
                        : prefix;
                    string[] parts = numericPart.Split('.');
                    if (parts.Length == 4 && parts.All(part => part.Length > 0 && int.TryParse(part, out _)))
                        return prefix;
                }
            }
            return raw;
        }

        private static string PickHigherVersion(string current, string candidate)
        {
            if (string.IsNullOrWhiteSpace(current)) return candidate;
            if (string.IsNullOrWhiteSpace(candidate)) return current;
            return ParseVersion(candidate) > ParseVersion(current) ? candidate : current;
        }

        private static Version ParseVersion(string value)
        {
            string normalized = (value ?? string.Empty).TrimStart('v', 'V');
            int suffix = normalized.IndexOfAny(new[] { '-', '+' });
            if (suffix >= 0) normalized = normalized.Substring(0, suffix);
            return Version.TryParse(normalized, out Version version)
                ? version
                : new Version(0, 0, 0, 0);
        }

        private static bool IsVersionedAppDirectoryName(string directoryName)
        {
            if (string.IsNullOrWhiteSpace(directoryName) ||
                !directoryName.StartsWith(VersionedAppDirectoryPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            return IsSafeVersion(directoryName.Substring(VersionedAppDirectoryPrefix.Length));
        }

        private static bool IsSafeVersion(string version)
        {
            if (string.IsNullOrWhiteSpace(version) || version == "." || version == "..") return false;
            if (version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return version.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' || c == '+');
        }

        private static bool HasSwitch(IEnumerable<string> args, string value)
        {
            return args != null && args.Any(a => string.Equals(a, value, StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasPrefix(IEnumerable<string> args, string prefix)
        {
            return args != null && args.Any(a => a != null && a.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsWithin(string root, string candidate)
        {
            string normalizedRoot = NormalizeDirectory(root);
            string normalizedCandidate = Path.GetFullPath(candidate);
            return string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase) ||
                   normalizedCandidate.StartsWith(
                       normalizedRoot + Path.DirectorySeparatorChar,
                       StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeDirectory(string path)
        {
            string full = Path.GetFullPath(path);
            string root = Path.GetPathRoot(full);
            return string.Equals(full, root, StringComparison.OrdinalIgnoreCase)
                ? full
                : full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private static bool TryDeleteIfEmpty(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return false;
                if (Directory.EnumerateFileSystemEntries(directory).Any()) return false;
                Directory.Delete(directory);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void TryDeleteDirectory(string directory)
        {
            try
            {
                if (Directory.Exists(directory))
                    Directory.Delete(directory, recursive: true);
            }
            catch
            {
            }
        }

        private static void TryDeleteFile(string path)
        {
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        private static void TryWriteLog(string dataRoot, Exception ex)
        {
            try
            {
                string directory = Path.Combine(dataRoot, UpdateDirectoryName);
                Directory.CreateDirectory(directory);
                File.AppendAllText(
                    Path.Combine(directory, "launcher-errors.log"),
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {ex}\r\n",
                    Encoding.UTF8);
            }
            catch
            {
            }
        }

        private sealed class LauncherState
        {
            [JsonPropertyName("schemaVersion")]
            public int SchemaVersion { get; set; }

            [JsonPropertyName("activeVersion")]
            public string ActiveVersion { get; set; }

            [JsonPropertyName("activePath")]
            public string ActivePath { get; set; }

            [JsonPropertyName("previousVersion")]
            public string PreviousVersion { get; set; }

            [JsonPropertyName("updatedAtUtc")]
            public DateTime UpdatedAtUtc { get; set; }
        }

        [JsonSerializable(typeof(LauncherState))]
        private partial class LauncherJsonContext : JsonSerializerContext
        {
        }
    }
}
