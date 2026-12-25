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
        private const string AppDirectoryName = "app";
        private const string UpdateDirectoryName = "Update";
        private const string DataRootPrefix = "--data-root=";
        private const string BootstrapRelativePath = "runtimes/_icc_bootstrap";
        private const uint MbIconError = 0x00000010;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);

        [STAThread]
        private static int Main(string[] args)
        {
            string root = NormalizeDirectory(AppContext.BaseDirectory);
            try
            {
                bool updateMode = HasSwitch(args, "--update-mode");
                string bootstrapRoot = Path.Combine(root, "runtimes", "_icc_bootstrap");
                string migratedVersion = null;
                if (!updateMode)
                    migratedVersion = TryMigrateBootstrap(root, bootstrapRoot);

                string entryPoint = ResolveEntryPoint(
                    root,
                    bootstrapRoot,
                    updateMode,
                    migratedVersion,
                    out string activeVersion);
                if (string.IsNullOrWhiteSpace(entryPoint) || !File.Exists(entryPoint))
                    throw new FileNotFoundException(
                        "未找到可启动的程序版本。请重新解压完整更新包。",
                        Path.Combine(root, AppDirectoryName));

                if (!updateMode && !string.IsNullOrWhiteSpace(activeVersion))
                    EnsureState(root, activeVersion);

                var startInfo = new ProcessStartInfo(entryPoint)
                {
                    WorkingDirectory = root,
                    UseShellExecute = false,
                    CreateNoWindow = false
                };

                if (!HasPrefix(args, DataRootPrefix))
                    startInfo.ArgumentList.Add(DataRootPrefix + root);
                foreach (string arg in args)
                    startInfo.ArgumentList.Add(arg);

                Process.Start(startInfo);
                return 0;
            }
            catch (Exception ex)
            {
                TryWriteLog(root, ex);
                MessageBoxW(IntPtr.Zero, ex.Message, "InkCanvasForClass", MbIconError);
                return 1;
            }
        }

        private static string ResolveEntryPoint(
            string root,
            string bootstrapRoot,
            bool updateMode,
            string preferredVersion,
            out string activeVersion)
        {
            activeVersion = null;
            string bootstrapEntry = FindNewestAppEntryPoint(
                Path.Combine(bootstrapRoot, AppDirectoryName),
                out string bootstrapVersion);

            if (updateMode)
            {
                activeVersion = bootstrapVersion;
                return bootstrapEntry;
            }

            if (IsSafeVersion(preferredVersion))
            {
                string preferredEntry = Path.Combine(
                    root,
                    AppDirectoryName,
                    preferredVersion,
                    LauncherFileName);
                if (File.Exists(preferredEntry))
                {
                    activeVersion = preferredVersion;
                    return preferredEntry;
                }
            }

            string stateVersion = ReadStateActiveVersion(root);
            if (IsSafeVersion(stateVersion))
            {
                string stateEntry = Path.Combine(
                    root,
                    AppDirectoryName,
                    stateVersion,
                    LauncherFileName);
                if (File.Exists(stateEntry))
                {
                    activeVersion = stateVersion;
                    return stateEntry;
                }
            }

            string installedEntry = FindNewestAppEntryPoint(
                Path.Combine(root, AppDirectoryName),
                out string installedVersion);
            if (!string.IsNullOrWhiteSpace(installedEntry))
            {
                activeVersion = installedVersion;
                return installedEntry;
            }

            activeVersion = bootstrapVersion;
            return bootstrapEntry;
        }

        private static string TryMigrateBootstrap(string root, string bootstrapRoot)
        {
            string migratedVersion = null;
            try
            {
                string bootstrapAppRoot = Path.Combine(bootstrapRoot, AppDirectoryName);
                if (!Directory.Exists(bootstrapAppRoot)) return null;

                string appRoot = Path.Combine(root, AppDirectoryName);
                Directory.CreateDirectory(appRoot);
                foreach (string sourceDirectory in Directory.GetDirectories(bootstrapAppRoot))
                {
                    string version = Path.GetFileName(sourceDirectory);
                    if (!IsSafeVersion(version)) continue;

                    string targetDirectory = Path.Combine(appRoot, version);
                    string sourceEntry = Path.Combine(sourceDirectory, LauncherFileName);
                    if (!File.Exists(sourceEntry)) continue;

                    if (Directory.Exists(targetDirectory))
                    {
                        if (File.Exists(Path.Combine(targetDirectory, LauncherFileName)))
                        {
                            TryDeleteDirectory(sourceDirectory);
                            migratedVersion = PickHigherVersion(migratedVersion, version);
                            continue;
                        }
                        TryDeleteDirectory(targetDirectory);
                    }

                    Directory.Move(sourceDirectory, targetDirectory);
                    migratedVersion = PickHigherVersion(migratedVersion, version);
                }

                CleanupLegacyRootRuntimeFiles(root, bootstrapRoot);
                TryDeleteDirectory(bootstrapRoot);
                TryDeleteIfEmpty(Path.Combine(root, "runtimes"));
            }
            catch (Exception ex)
            {
                TryWriteLog(root, ex);
            }
            return migratedVersion;
        }

        private static string PickHigherVersion(string current, string candidate)
        {
            if (string.IsNullOrWhiteSpace(current)) return candidate;
            if (string.IsNullOrWhiteSpace(candidate)) return current;
            Version currentVersion = ParseVersion(current);
            Version candidateVersion = ParseVersion(candidate);
            return candidateVersion > currentVersion ? candidate : current;
        }

        private static void CleanupLegacyRootRuntimeFiles(string root, string bootstrapRoot)
        {
            string listPath = Path.Combine(bootstrapRoot, "runtime-files.txt");
            if (!File.Exists(listPath)) return;

            foreach (string rawLine in File.ReadAllLines(listPath, Encoding.UTF8))
            {
                string relative = rawLine?.Trim();
                if (string.IsNullOrWhiteSpace(relative) ||
                    string.Equals(relative, LauncherFileName, StringComparison.OrdinalIgnoreCase))
                    continue;

                string candidate = Path.GetFullPath(
                    Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
                if (!IsWithin(root, candidate) || !File.Exists(candidate)) continue;
                try { File.Delete(candidate); } catch { }

                string parent = Path.GetDirectoryName(candidate);
                while (!string.IsNullOrWhiteSpace(parent) &&
                       !string.Equals(parent, root, StringComparison.OrdinalIgnoreCase) &&
                       IsWithin(root, parent))
                {
                    if (!TryDeleteIfEmpty(parent)) break;
                    parent = Path.GetDirectoryName(parent);
                }
            }
        }

        private static string FindNewestAppEntryPoint(string appRoot, out string version)
        {
            version = null;
            try
            {
                if (!Directory.Exists(appRoot)) return null;
                var candidates = Directory.GetDirectories(appRoot)
                    .Select(path => new
                    {
                        Path = path,
                        Version = Path.GetFileName(path),
                        EntryPoint = Path.Combine(path, LauncherFileName)
                    })
                    .Where(item => IsSafeVersion(item.Version) && File.Exists(item.EntryPoint))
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

        private static string ReadStateActiveVersion(string root)
        {
            try
            {
                string path = Path.Combine(root, UpdateDirectoryName, "state.json");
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

        private static void EnsureState(string root, string activeVersion)
        {
            try
            {
                string updateDirectory = Path.Combine(root, UpdateDirectoryName);
                string statePath = Path.Combine(updateDirectory, "state.json");
                string existingVersion = ReadStateActiveVersion(root);
                if (string.Equals(existingVersion, activeVersion, StringComparison.OrdinalIgnoreCase))
                    return;

                Directory.CreateDirectory(updateDirectory);
                var state = new LauncherState
                {
                    SchemaVersion = 1,
                    ActiveVersion = activeVersion,
                    ActivePath = $"{AppDirectoryName}/{activeVersion}/{LauncherFileName}",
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
                TryWriteLog(root, ex);
            }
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

        private static void TryWriteLog(string root, Exception ex)
        {
            try
            {
                string directory = Path.Combine(root, UpdateDirectoryName);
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
