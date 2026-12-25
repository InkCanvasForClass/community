using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Ink_Canvas.Helpers
{
    internal static class DataLayoutMigrator
    {
        private static readonly HashSet<string> ReservedPluginSubdirectories =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                AppPaths.InstalledPluginsDirectoryName,
                AppPaths.PluginConfigsDirectoryName,
                AppPaths.PluginPackagesDirectoryName,
                AppPaths.PluginCacheDirectoryName
            };

        private static readonly HashSet<string> ReservedLogSubdirectories =
            new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                AppPaths.AppLogsDirectoryName,
                AppPaths.CrashLogsDirectoryName,
                AppPaths.DiagnosticLogsDirectoryName,
                AppPaths.LogPluginsDirectoryName
            };

        public static void EnsureMigrated(string dataRoot)
        {
            if (string.IsNullOrWhiteSpace(dataRoot)) return;
            dataRoot = AppPaths.NormalizeDirectory(dataRoot);

            string conflictRoot = Path.Combine(
                dataRoot,
                AppPaths.UpdateDirectoryName,
                "layout-migration-conflicts",
                DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));

            string pluginsRoot = AppPaths.GetPluginsDirectory(dataRoot);
            string installedPlugins = AppPaths.GetInstalledPluginsDirectory(dataRoot);
            string pluginConfigs = AppPaths.GetPluginConfigsDirectory(dataRoot);
            string pluginPackages = AppPaths.GetPluginPackagesDirectory(dataRoot);
            string pluginCache = AppPaths.GetPluginCacheDirectory(dataRoot);

            TryCreateDirectory(pluginsRoot);
            TryCreateDirectory(installedPlugins);
            TryCreateDirectory(pluginConfigs);
            TryCreateDirectory(pluginPackages);
            TryCreateDirectory(pluginCache);

            MoveChildrenExceptReserved(
                pluginsRoot,
                installedPlugins,
                ReservedPluginSubdirectories,
                conflictRoot,
                Path.Combine(AppPaths.PluginsDirectoryName, AppPaths.InstalledPluginsDirectoryName));
            MoveOrMergeDirectory(
                Path.Combine(dataRoot, "PluginConfigs"),
                pluginConfigs,
                conflictRoot,
                Path.Combine(AppPaths.PluginsDirectoryName, AppPaths.PluginConfigsDirectoryName));
            MoveOrMergeDirectory(
                Path.Combine(dataRoot, "PluginPackages"),
                pluginPackages,
                conflictRoot,
                Path.Combine(AppPaths.PluginsDirectoryName, AppPaths.PluginPackagesDirectoryName));
            MoveOrMergeDirectory(
                Path.Combine(dataRoot, "PluginMarketCache"),
                pluginCache,
                conflictRoot,
                Path.Combine(AppPaths.PluginsDirectoryName, AppPaths.PluginCacheDirectoryName));

            string logsRoot = AppPaths.GetLogsDirectory(dataRoot);
            string appLogs = AppPaths.GetAppLogsDirectory(dataRoot);
            string crashLogs = AppPaths.GetCrashLogsDirectory(dataRoot);
            string diagnosticLogs = AppPaths.GetDiagnosticLogsDirectory(dataRoot);
            string pluginLogs = AppPaths.GetPluginLogsDirectory(dataRoot);

            TryCreateDirectory(logsRoot);
            TryCreateDirectory(appLogs);
            TryCreateDirectory(crashLogs);
            TryCreateDirectory(diagnosticLogs);
            TryCreateDirectory(pluginLogs);

            MoveLegacyLogsRoot(
                logsRoot,
                appLogs,
                diagnosticLogs,
                ReservedLogSubdirectories,
                conflictRoot,
                AppPaths.LogsDirectoryName);
            MoveFileIfExists(
                Path.Combine(dataRoot, "Log.txt"),
                Path.Combine(appLogs, "Log.txt"),
                conflictRoot,
                Path.Combine(AppPaths.LogsDirectoryName, AppPaths.AppLogsDirectoryName, "Log.txt"));
            MoveOrMergeDirectory(
                Path.Combine(dataRoot, "Crashes"),
                crashLogs,
                conflictRoot,
                Path.Combine(AppPaths.LogsDirectoryName, AppPaths.CrashLogsDirectoryName));
            MoveLegacyPluginLogs(
                Path.Combine(dataRoot, "PluginLogs"),
                pluginLogs,
                conflictRoot);
        }

        private static void MoveLegacyLogsRoot(
            string logsRoot,
            string appLogs,
            string diagnosticLogs,
            HashSet<string> reservedNames,
            string conflictRoot,
            string relativeRoot)
        {
            try
            {
                if (!Directory.Exists(logsRoot)) return;
                foreach (string file in Directory.GetFiles(logsRoot))
                {
                    string name = Path.GetFileName(file);
                    string destinationRoot = IsDiagnosticLogFile(name) ? diagnosticLogs : appLogs;
                    string relativeDirectory = IsDiagnosticLogFile(name)
                        ? AppPaths.DiagnosticLogsDirectoryName
                        : AppPaths.AppLogsDirectoryName;
                    MoveFileIfExists(
                        file,
                        Path.Combine(destinationRoot, name),
                        conflictRoot,
                        Path.Combine(relativeRoot, relativeDirectory, name));
                }

                foreach (string directory in Directory.GetDirectories(logsRoot))
                {
                    string name = Path.GetFileName(directory);
                    if (reservedNames.Contains(name)) continue;
                    MoveOrMergeDirectory(
                        directory,
                        Path.Combine(appLogs, name),
                        conflictRoot,
                        Path.Combine(relativeRoot, AppPaths.AppLogsDirectoryName, name));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DataLayoutMigrator] MoveLegacyLogsRoot failed: {ex.Message}");
            }
        }

        private static bool IsDiagnosticLogFile(string fileName)
        {
            if (string.IsNullOrEmpty(fileName)) return false;
            return fileName.StartsWith("MemoryBreakdown_", StringComparison.OrdinalIgnoreCase) ||
                   fileName.StartsWith("BarTrace_", StringComparison.OrdinalIgnoreCase) ||
                   fileName.StartsWith("TouchSuite.App_", StringComparison.OrdinalIgnoreCase);
        }

        private static void MoveLegacyPluginLogs(
            string legacyRoot,
            string pluginLogsRoot,
            string conflictRoot)
        {
            if (!Directory.Exists(legacyRoot)) return;
            try
            {
                foreach (string file in Directory.GetFiles(legacyRoot))
                {
                    string name = Path.GetFileName(file);
                    string pluginId = Path.GetFileNameWithoutExtension(name);
                    if (string.IsNullOrWhiteSpace(pluginId)) pluginId = "unknown";
                    MoveFileIfExists(
                        file,
                        Path.Combine(pluginLogsRoot, pluginId, name),
                        conflictRoot,
                        Path.Combine(
                            AppPaths.LogsDirectoryName,
                            AppPaths.LogPluginsDirectoryName,
                            pluginId,
                            name));
                }

                foreach (string directory in Directory.GetDirectories(legacyRoot))
                {
                    string name = Path.GetFileName(directory);
                    MoveOrMergeDirectory(
                        directory,
                        Path.Combine(pluginLogsRoot, name),
                        conflictRoot,
                        Path.Combine(
                            AppPaths.LogsDirectoryName,
                            AppPaths.LogPluginsDirectoryName,
                            name));
                }

                TryDeleteIfEmpty(legacyRoot);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DataLayoutMigrator] MoveLegacyPluginLogs failed: {ex.Message}");
            }
        }

        private static void MoveChildrenExceptReserved(
            string sourceRoot,
            string destinationRoot,
            HashSet<string> reservedNames,
            string conflictRoot,
            string relativeRoot)
        {
            try
            {
                if (!Directory.Exists(sourceRoot)) return;
                foreach (string file in Directory.GetFiles(sourceRoot))
                {
                    string name = Path.GetFileName(file);
                    MoveFileIfExists(
                        file,
                        Path.Combine(destinationRoot, name),
                        conflictRoot,
                        Path.Combine(relativeRoot, name));
                }

                foreach (string directory in Directory.GetDirectories(sourceRoot))
                {
                    string name = Path.GetFileName(directory);
                    if (reservedNames.Contains(name)) continue;
                    MoveOrMergeDirectory(
                        directory,
                        Path.Combine(destinationRoot, name),
                        conflictRoot,
                        Path.Combine(relativeRoot, name));
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DataLayoutMigrator] MoveChildrenExceptReserved failed: {ex.Message}");
            }
        }

        private static void MoveOrMergeDirectory(
            string source,
            string destination,
            string conflictRoot,
            string relativePath)
        {
            if (!Directory.Exists(source)) return;
            try
            {
                if (File.Exists(destination))
                {
                    MoveToConflict(source, relativePath, conflictRoot);
                    return;
                }

                if (!Directory.Exists(destination))
                {
                    TryCreateDirectory(Path.GetDirectoryName(destination));
                    Directory.Move(source, destination);
                    return;
                }

                foreach (string file in Directory.GetFiles(source))
                {
                    string name = Path.GetFileName(file);
                    MoveFileIfExists(
                        file,
                        Path.Combine(destination, name),
                        conflictRoot,
                        Path.Combine(relativePath, name));
                }

                foreach (string directory in Directory.GetDirectories(source))
                {
                    string name = Path.GetFileName(directory);
                    MoveOrMergeDirectory(
                        directory,
                        Path.Combine(destination, name),
                        conflictRoot,
                        Path.Combine(relativePath, name));
                }

                TryDeleteIfEmpty(source);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DataLayoutMigrator] MoveOrMergeDirectory failed for {source}: {ex.Message}");
            }
        }

        private static void MoveFileIfExists(
            string source,
            string destination,
            string conflictRoot,
            string relativePath)
        {
            if (!File.Exists(source)) return;
            try
            {
                if (File.Exists(destination) || Directory.Exists(destination))
                {
                    MoveToConflict(source, relativePath, conflictRoot);
                    return;
                }

                TryCreateDirectory(Path.GetDirectoryName(destination));
                File.Move(source, destination);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DataLayoutMigrator] MoveFileIfExists failed for {source}: {ex.Message}");
            }
        }

        private static void MoveToConflict(string source, string relativePath, string conflictRoot)
        {
            string target = Path.Combine(conflictRoot, relativePath);
            TryCreateDirectory(Path.GetDirectoryName(target));
            target = GetAvailableConflictPath(target);
            if (Directory.Exists(source))
                Directory.Move(source, target);
            else if (File.Exists(source))
                File.Move(source, target);
        }

        private static string GetAvailableConflictPath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            string directory = Path.GetDirectoryName(path);
            string stem = Path.GetFileNameWithoutExtension(path);
            string extension = Path.GetExtension(path);
            for (int i = 2; i < 1000; i++)
            {
                string candidate = Path.Combine(directory, $"{stem} ({i}){extension}");
                if (!File.Exists(candidate) && !Directory.Exists(candidate))
                    return candidate;
            }
            return path + "." + Guid.NewGuid().ToString("N");
        }

        private static void TryCreateDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory)) return;
            try
            {
                Directory.CreateDirectory(directory);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[DataLayoutMigrator] CreateDirectory failed for {directory}: {ex.Message}");
            }
        }

        private static void TryDeleteIfEmpty(string directory)
        {
            try
            {
                if (!Directory.Exists(directory)) return;
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                    Directory.Delete(directory);
            }
            catch
            {
            }
        }
    }
}
