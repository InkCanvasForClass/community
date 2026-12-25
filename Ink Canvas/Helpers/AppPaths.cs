using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Ink_Canvas.Helpers
{
    /// <summary>
    /// Resolves the shared data/install root independently from the versioned runtime directory.
    /// Persistent state lives under <see cref="RootPath"/>; assemblies and runtime files live under
    /// <c>app/&lt;version&gt;</c> (or the legacy flat directory).
    /// </summary>
    internal static class AppPaths
    {
        public const string DataRootArgumentPrefix = "--data-root=";
        public const string DataRootEnvironmentVariable = "INKCANVAS_DATA_ROOT";
        public const string AppDirectoryName = "app";
        public const string UpdateDirectoryName = "Update";
        public const string StateFileName = "state.json";
        public const string PendingTransactionFileName = "pending.json";
        public const string LauncherFileName = "InkCanvasForClass.exe";
        public const string LegacyBootstrapRoot = "runtimes/_icc_bootstrap";

        public static string ResolveRootPath(string[] args)
        {
            return ResolveRootPath(args, AppContext.BaseDirectory);
        }

        internal static string ResolveRootPath(string[] args, string runtimeDirectory)
        {
            string explicitRoot = FindArgumentValue(args, DataRootArgumentPrefix);
            if (string.IsNullOrWhiteSpace(explicitRoot))
                explicitRoot = Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);

            if (!string.IsNullOrWhiteSpace(explicitRoot))
                return NormalizeDirectory(explicitRoot);

            string normalizedRuntime = NormalizeDirectory(runtimeDirectory);
            if (!string.IsNullOrWhiteSpace(normalizedRuntime))
            {
                try
                {
                    var runtimeInfo = new DirectoryInfo(normalizedRuntime);
                    var appInfo = runtimeInfo.Parent;
                    var rootInfo = appInfo?.Parent;
                    if (appInfo != null &&
                        rootInfo != null &&
                        string.Equals(appInfo.Name, AppDirectoryName, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(rootInfo.Name, "_icc_bootstrap", StringComparison.OrdinalIgnoreCase))
                    {
                        return NormalizeDirectory(rootInfo.FullName);
                    }
                }
                catch
                {
                }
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

        public static string GetUpdateDirectory(string rootPath)
        {
            return Path.Combine(NormalizeDirectory(rootPath), UpdateDirectoryName);
        }

        public static string GetUpdateCacheDirectory(string rootPath)
        {
            return Path.Combine(GetUpdateDirectory(rootPath), "cache");
        }

        public static string GetUpdateStagingDirectory(string rootPath)
        {
            return Path.Combine(GetUpdateDirectory(rootPath), "staging");
        }

        public static string GetUpdatePayloadDirectory(string rootPath)
        {
            return Path.Combine(GetUpdateDirectory(rootPath), "payload");
        }

        public static string GetUpdateTrashDirectory(string rootPath)
        {
            return Path.Combine(GetUpdateDirectory(rootPath), "trash");
        }

        public static string GetVersionedAppDirectory(string rootPath, string version)
        {
            return Path.Combine(NormalizeDirectory(rootPath), AppDirectoryName, version);
        }

        public static string GetVersionedEntryPoint(string rootPath, string version)
        {
            return Path.Combine(GetVersionedAppDirectory(rootPath, version), LauncherFileName);
        }

        public static string GetLauncherPath(string rootPath)
        {
            return Path.Combine(NormalizeDirectory(rootPath), LauncherFileName);
        }

        public static string GetStateFilePath(string rootPath)
        {
            return Path.Combine(GetUpdateDirectory(rootPath), StateFileName);
        }

        public static string GetPendingTransactionFilePath(string rootPath)
        {
            return Path.Combine(GetUpdateDirectory(rootPath), PendingTransactionFileName);
        }

        /// <summary>
        /// Returns the stable root executable used by shortcuts, file associations and auto-start.
        /// Legacy flat installations keep using their current executable until the launcher exists.
        /// </summary>
        public static string GetLaunchTargetPath()
        {
            try
            {
                string root = NormalizeDirectory(App.RootPath);
                string launcher = GetLauncherPath(root);
                string appDirectory = Path.Combine(root, AppDirectoryName);
                if (Directory.Exists(appDirectory) && File.Exists(launcher))
                    return launcher;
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
    }
}
