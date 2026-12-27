using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Resolves the installation root independently from the persistent data directory.
    /// Layout: root/InkCanvasForClass.exe + root/app-&lt;version&gt;/ + root/data/.
    /// </summary>
    internal static class AppPaths
    {
        public const string DataRootArgumentPrefix = "--data-root=";
        public const string InstallRootArgumentPrefix = "--install-root=";
        public const string DataRootEnvironmentVariable = "INKCANVAS_DATA_ROOT";
        public const string DataDirectoryName = "data";
        public const string VersionedAppDirectoryPrefix = "app-";
        public const string LegacyAppDirectoryName = "app";
        public const string UpdateDirectoryName = "Update";
        public const string PluginsDirectoryName = "Plugins";
        public const string InstalledPluginsDirectoryName = "Installed";
        public const string PluginConfigsDirectoryName = "Configs";
        public const string PluginPackagesDirectoryName = "Packages";
        public const string PluginCacheDirectoryName = "Cache";
        public const string LogsDirectoryName = "Logs";
        public const string AppLogsDirectoryName = "App";
        public const string CrashLogsDirectoryName = "Crashes";
        public const string DiagnosticLogsDirectoryName = "Diagnostics";
        public const string LogPluginsDirectoryName = "Plugins";
        public const string StateFileName = "state.json";
        public const string PendingTransactionFileName = "pending.json";
        public const string LauncherFileName = "InkCanvasForClass.exe";
        public const string LegacyBootstrapRoot = "runtimes/_icc_bootstrap";

        public static string ResolveRootPath(string[] args)
        {
            return ResolveRootPath(args, AppContext.BaseDirectory);
        }

        /// <summary>
        /// Returns the persistent data directory passed through --data-root, or root/data derived
        /// from the versioned runtime directory.
        /// </summary>
        internal static string ResolveRootPath(string[] args, string runtimeDirectory)
        {
            string explicitDataRoot = FindArgumentValue(args, DataRootArgumentPrefix);
            if (string.IsNullOrWhiteSpace(explicitDataRoot))
                explicitDataRoot = Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(explicitDataRoot))
                return NormalizeDirectory(explicitDataRoot);

            string installRoot = ResolveInstallRoot(args, runtimeDirectory);
            if (!string.IsNullOrWhiteSpace(installRoot))
                return Path.Combine(installRoot, DataDirectoryName);

            return NormalizeDirectory(runtimeDirectory);
        }

        internal static string ResolveInstallRoot(string[] args, string runtimeDirectory)
        {
            string explicitInstallRoot = FindArgumentValue(args, InstallRootArgumentPrefix);
            if (!string.IsNullOrWhiteSpace(explicitInstallRoot))
                return NormalizeDirectory(explicitInstallRoot);

            string normalizedRuntime = NormalizeDirectory(runtimeDirectory);
            if (string.IsNullOrWhiteSpace(normalizedRuntime)) return normalizedRuntime;

            try
            {
                var runtimeInfo = new DirectoryInfo(normalizedRuntime);
                if (IsVersionedAppDirectoryName(runtimeInfo.Name) && runtimeInfo.Parent != null)
                {
                    var parent = runtimeInfo.Parent;
                    if (string.Equals(parent.Name, "_icc_bootstrap", StringComparison.OrdinalIgnoreCase) &&
                        parent.Parent != null &&
                        string.Equals(parent.Parent.Name, "runtimes", StringComparison.OrdinalIgnoreCase) &&
                        parent.Parent.Parent != null)
                    {
                        return NormalizeDirectory(parent.Parent.Parent.FullName);
                    }

                    return NormalizeDirectory(parent.FullName);
                }

                // Compatibility with the short-lived root/app/<version> layout.
                if (runtimeInfo.Parent != null &&
                    string.Equals(runtimeInfo.Parent.Name, LegacyAppDirectoryName, StringComparison.OrdinalIgnoreCase) &&
                    runtimeInfo.Parent.Parent != null)
                {
                    return NormalizeDirectory(runtimeInfo.Parent.Parent.FullName);
                }
            }
            catch
            {
            }

            return normalizedRuntime;
        }

        internal static string FindArgumentValue(string[] args, string prefix)
        {
            if (args == null || string.IsNullOrEmpty(prefix)) return null;
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                if (string.IsNullOrEmpty(arg)) continue;

                if (arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                {
                    string value = arg.Substring(prefix.Length).Trim();
                    if (value.Length >= 2 &&
                        ((value[0] == '"' && value[value.Length - 1] == '"') ||
                         (value[0] == '\'' && value[value.Length - 1] == '\'')))
                    {
                        value = value.Substring(1, value.Length - 2);
                    }
                    return value;
                }

                if (string.Equals(arg, prefix.TrimEnd('='), StringComparison.OrdinalIgnoreCase) &&
                    i + 1 < args.Length)
                {
                    return args[i + 1]?.Trim().Trim('"');
                }
            }
            return null;
        }

        public static string GetDataDirectory(string installRoot)
        {
            return Path.Combine(NormalizeDirectory(installRoot), DataDirectoryName);
        }

        /// <summary>Update state/cache lives under the persistent data directory.</summary>
        public static string GetUpdateDirectory(string dataRoot)
        {
            return Path.Combine(NormalizeDirectory(dataRoot), UpdateDirectoryName);
        }

        public static string GetUpdateCacheDirectory(string dataRoot)
        {
            return Path.Combine(GetUpdateDirectory(dataRoot), "cache");
        }

        public static string GetUpdateStagingDirectory(string dataRoot)
        {
            return Path.Combine(GetUpdateDirectory(dataRoot), "staging");
        }

        public static string GetUpdatePayloadDirectory(string dataRoot)
        {
            return Path.Combine(GetUpdateDirectory(dataRoot), "payload");
        }

        public static string GetUpdateTrashDirectory(string dataRoot)
        {
            return Path.Combine(GetUpdateDirectory(dataRoot), "trash");
        }

        public static string GetPluginsDirectory(string dataRoot)
        {
            return Path.Combine(NormalizeDirectory(dataRoot), PluginsDirectoryName);
        }

        public static string GetInstalledPluginsDirectory(string dataRoot)
        {
            return Path.Combine(GetPluginsDirectory(dataRoot), InstalledPluginsDirectoryName);
        }

        public static string GetPluginConfigsDirectory(string dataRoot)
        {
            return Path.Combine(GetPluginsDirectory(dataRoot), PluginConfigsDirectoryName);
        }

        public static string GetPluginPackagesDirectory(string dataRoot)
        {
            return Path.Combine(GetPluginsDirectory(dataRoot), PluginPackagesDirectoryName);
        }

        public static string GetPluginCacheDirectory(string dataRoot)
        {
            return Path.Combine(GetPluginsDirectory(dataRoot), PluginCacheDirectoryName);
        }

        public static string GetLogsDirectory(string dataRoot)
        {
            return Path.Combine(NormalizeDirectory(dataRoot), LogsDirectoryName);
        }

        public static string GetAppLogsDirectory(string dataRoot)
        {
            return Path.Combine(GetLogsDirectory(dataRoot), AppLogsDirectoryName);
        }

        public static string GetCrashLogsDirectory(string dataRoot)
        {
            return Path.Combine(GetLogsDirectory(dataRoot), CrashLogsDirectoryName);
        }

        public static string GetDiagnosticLogsDirectory(string dataRoot)
        {
            return Path.Combine(GetLogsDirectory(dataRoot), DiagnosticLogsDirectoryName);
        }

        public static string GetPluginLogsDirectory(string dataRoot)
        {
            return Path.Combine(GetLogsDirectory(dataRoot), LogPluginsDirectoryName);
        }

        public static string GetVersionedAppDirectory(string installRoot, string version)
        {
            string normalizedVersion = VersionedUpdateManifest.NormalizeVersion(version);
            return Path.Combine(
                NormalizeDirectory(installRoot),
                VersionedAppDirectoryPrefix + normalizedVersion);
        }

        public static string GetVersionedEntryPoint(string installRoot, string version)
        {
            return Path.Combine(GetVersionedAppDirectory(installRoot, version), LauncherFileName);
        }

        public static string GetLauncherPath(string installRoot)
        {
            return Path.Combine(NormalizeDirectory(installRoot), LauncherFileName);
        }

        public static string GetStateFilePath(string dataRoot)
        {
            return Path.Combine(GetUpdateDirectory(dataRoot), StateFileName);
        }

        public static string GetPendingTransactionFilePath(string dataRoot)
        {
            return Path.Combine(GetUpdateDirectory(dataRoot), PendingTransactionFileName);
        }

        public static bool IsVersionedAppDirectoryName(string directoryName)
        {
            if (string.IsNullOrWhiteSpace(directoryName) ||
                !directoryName.StartsWith(VersionedAppDirectoryPrefix, StringComparison.OrdinalIgnoreCase))
                return false;
            return IsSafeVersionName(directoryName.Substring(VersionedAppDirectoryPrefix.Length));
        }

        public static string GetVersionFromAppDirectoryName(string directoryName)
        {
            return IsVersionedAppDirectoryName(directoryName)
                ? directoryName.Substring(VersionedAppDirectoryPrefix.Length)
                : null;
        }

        /// <summary>
        /// Stable root executable used by shortcuts, file associations and auto-start.
        /// </summary>
        public static string GetLaunchTargetPath()
        {
            try
            {
                string installRoot = NormalizeDirectory(App.InstallRootPath);
                if (!string.IsNullOrWhiteSpace(installRoot))
                {
                    string launcher = GetLauncherPath(installRoot);
                    if (File.Exists(launcher))
                        return launcher;
                }
            }
            catch
            {
            }

            return GetCurrentProcessPath();
        }

        public static string GetCurrentProcessPath()
        {
            string path = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(path))
            {
                try { path = Process.GetCurrentProcess().MainModule?.FileName; }
                catch { }
            }
            return string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);
        }

        public static bool IsSafeVersionName(string version)
        {
            if (string.IsNullOrWhiteSpace(version) || version == "." || version == "..") return false;
            if (version.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            if (version.Contains(Path.DirectorySeparatorChar) || version.Contains(Path.AltDirectorySeparatorChar)) return false;
            return version.All(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' || c == '_' || c == '+');
        }

        public static bool IsPathWithin(string root, string candidate)
        {
            try
            {
                string normalizedRoot = NormalizeDirectory(root);
                string normalizedCandidate = Path.GetFullPath(candidate);
                if (string.Equals(normalizedRoot, normalizedCandidate, StringComparison.OrdinalIgnoreCase))
                    return true;
                return normalizedCandidate.StartsWith(
                    normalizedRoot + Path.DirectorySeparatorChar,
                    StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public static string NormalizeDirectory(string path)
        {
            if (string.IsNullOrWhiteSpace(path)) return path;
            string full = Path.GetFullPath(path.Trim().Trim('"'));
            string root = Path.GetPathRoot(full);
            if (string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
                return full;
            return full.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        /// <summary>
        /// 判断已配置的自动保存路径是否仍指向旧扁平布局的默认根目录 Saves（installRoot\Saves），
        /// 且当前运行在独立的 data 目录下（installRoot != dataRoot）。
        /// 用于在根目录 Saves 因个别残留文件未被删空时，依然把默认保存路径迁移到 data\Saves，
        /// 同时不影响用户自定义的其他盘/目录路径。
        /// </summary>
        internal static bool IsLegacyDefaultAutoSavedStrokesLocation(
            string configuredSavePath,
            string installRootPath,
            string dataRootPath)
        {
            if (string.IsNullOrWhiteSpace(configuredSavePath) ||
                string.IsNullOrWhiteSpace(installRootPath) ||
                string.IsNullOrWhiteSpace(dataRootPath))
            {
                return false;
            }

            try
            {
                string normalizedInstallRoot = NormalizeDirectory(installRootPath);
                string normalizedDataRoot = NormalizeDirectory(dataRootPath);
                if (string.Equals(normalizedInstallRoot, normalizedDataRoot, StringComparison.OrdinalIgnoreCase))
                    return false;

                string normalizedSavePath = NormalizeDirectory(configuredSavePath);
                string legacyDefaultSaves = NormalizeDirectory(Path.Combine(normalizedInstallRoot, "Saves"));
                return string.Equals(normalizedSavePath, legacyDefaultSaves, StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }
}
