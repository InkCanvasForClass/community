using Ink_Canvas.Ink.Gpu;
using Ink_Canvas.Properties;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Helpers
{
    internal class AutoUpdateHelper
    {
        // 定义超时时间为10秒
        private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);
        private static readonly Regex ReleaseVersionPattern = new Regex(
            @"^[vV]?(?<base>\d+\.\d+\.\d+(?:\.\d+)?)(?:-(?<channel>beta|preview)(?<sequence>[1-9]\d*))?$",
            RegexOptions.IgnoreCase | RegexOptions.Compiled);
        internal const string UpdateRepositoryOverrideEnvironmentVariable = "ICC_UPDATE_REPOSITORY";
        internal const string PolicyControlledMinimumVersion = "1.8.1.8";
        private static readonly Version PolicyControlledPrereleaseBaseVersion = new Version(1, 8, 1, 10);
        private static string UpdateCachePath => AppPaths.GetUpdateCacheDirectory(App.RootPath);
        private static string UpdateStagingPath => AppPaths.GetUpdateStagingDirectory(App.RootPath);
        private static string statusFilePath;
        private static readonly HashSet<string> UpdateFilesToOverwrite = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "InkCanvas.IACoreHelper.exe",
            "InkCanvas.IACoreHelper.exe.config",
            "InkCanvas.LiquidGlassMagHost.deps.json",
            "InkCanvas.LiquidGlassMagHost.dll",
            "InkCanvas.LiquidGlassMagHost.exe",
            "InkCanvas.LiquidGlassMagHost.runtimeconfig.json",
            "InkCanvasForClass.deps.json",
            "InkCanvasForClass.dll",
            "InkCanvasForClass.dll.config",
            "InkCanvasForClass.exe",
            "InkCanvasForClass.runtimeconfig.json"
        };
        private static readonly HashSet<string> UpdateDirectoriesToOverwrite = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "runtimes"
        };
        // 全局下载取消令牌集合；UI 通过 RequestCancelDownload 取消所有进行中的下载。
        // 并发下载会话互不取消（避免静默更新定时器二次触发把正在进行的下载误判为用户取消）。
        private static readonly HashSet<CancellationTokenSource> _activeDownloadSessions = new HashSet<CancellationTokenSource>();
        private static readonly object _activeDownloadLock = new object();
        private static int _installHandoffActive;

        // 下载失败原因分类，供 UI 展示精确提示（避免把完整性/文件占用错误统一显示为"网络错误"）
        public enum DownloadFailureReason
        {
            None,
            NetworkOrAllLinesFailed,
            IntegrityCheckFailed,
            FileInUse,
            MergeFailed,
            Cancelled
        }

        public static DownloadFailureReason LastDownloadFailure { get; private set; } = DownloadFailureReason.None;

        internal static bool TryGetUpdateRepositoryOverride(out string repository)
        {
            repository = null;
            string configured;
            try
            {
                configured = Environment.GetEnvironmentVariable(UpdateRepositoryOverrideEnvironmentVariable);
            }
            catch
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(configured))
                return false;

            string trimmed = configured.Trim().Trim('/');
            string[] parts = trimmed.Split('/');
            if (parts.Length != 2 ||
                !Regex.IsMatch(parts[0], @"^[A-Za-z0-9_.-]+$") ||
                !Regex.IsMatch(parts[1], @"^[A-Za-z0-9_.-]+$"))
            {
                return false;
            }

            repository = parts[0] + "/" + parts[1];
            return true;
        }

        internal static string GetGithubReleaseRepository(UpdateChannel channel)
        {
            if (TryGetUpdateRepositoryOverride(out string repository))
                return repository;
            if (GetUpdateBranch() == "net10")
                return "InkCanvasForClass/community-release";
            if (channel == UpdateChannel.Release)
                return "InkCanvasForClass/community";
            return "InkCanvasForClass/community-beta";
        }

        internal static List<string> GetGithubReleaseHistoryRepositories(UpdateChannel channel)
        {
            var repositories = new List<string>();
            if (TryGetUpdateRepositoryOverride(out string overrideRepository))
            {
                repositories.Add(overrideRepository);
                return repositories;
            }

            void AddRepository(string repository)
            {
                if (string.IsNullOrWhiteSpace(repository)) return;
                if (repositories.Any(existing =>
                        string.Equals(existing, repository, StringComparison.OrdinalIgnoreCase)))
                    return;
                repositories.Add(repository);
            }

            AddRepository(GetGithubReleaseRepository(channel));
            AddRepository("InkCanvasForClass/community-release");
            AddRepository("InkCanvasForClass/community");
            if (channel != UpdateChannel.Release)
            {
                AddRepository("InkCanvasForClass/community-beta");
                AddRepository("InkCanvasForClass/community-update");
            }
            return repositories;
        }

        internal static string GetGithubReleasesApiUrl(UpdateChannel channel)
        {
            return $"https://api.github.com/repos/{GetGithubReleaseRepository(channel)}/releases";
        }

        private static void SetDownloadFailure(DownloadFailureReason reason)
        {
            LastDownloadFailure = reason;
        }

        public static void RequestCancelDownload()
        {
            lock (_activeDownloadLock)
            {
                foreach (var cts in _activeDownloadSessions)
                {
                    try { cts?.Cancel(); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Update] 请求取消下载时取消 CancellationTokenSource 失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                }
            }
        }

        private static CancellationTokenSource BeginDownloadSession()
        {
            var cts = new CancellationTokenSource();
            lock (_activeDownloadLock)
            {
                _activeDownloadSessions.Add(cts);
            }
            return cts;
        }

        private static void EndDownloadSession(CancellationTokenSource cts)
        {
            lock (_activeDownloadLock)
            {
                _activeDownloadSessions.Remove(cts);
            }
            try { cts?.Dispose(); }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Update] 释放下载会话 CancellationTokenSource 失败: {ex.Message}", LogHelper.LogType.Info);
            }
        }

        public static UpdatePackageArchitecture GetUpdatePackageArchitecture()
        {
            UpdatePackageArchitecture configured = UpdatePackageArchitecture.Auto;
            try
            {
                configured = MainWindow.Settings?.Startup?.UpdatePackageArchitecture ?? UpdatePackageArchitecture.Auto;
            }
            catch
            {
            }

            if (configured == UpdatePackageArchitecture.X86 ||
                configured == UpdatePackageArchitecture.X64 ||
                configured == UpdatePackageArchitecture.Arm64)
            {
                return configured;
            }

            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X86 => UpdatePackageArchitecture.X86,
                Architecture.Arm64 => UpdatePackageArchitecture.Arm64,
                _ => UpdatePackageArchitecture.X64
            };
        }

        public static bool IsX64UpdatePackageSelected()
        {
            return GetUpdatePackageArchitecture() == UpdatePackageArchitecture.X64;
        }

        internal static string GetUpdateArchitectureToken(UpdatePackageArchitecture architecture)
        {
            switch (architecture)
            {
                case UpdatePackageArchitecture.X86:
                    return "x86";
                case UpdatePackageArchitecture.Arm64:
                    return "arm64";
                default:
                    return "x64";
            }
        }

        public static string GetUpdateArchitectureToken()
        {
            return GetUpdateArchitectureToken(GetUpdatePackageArchitecture());
        }

        public static bool IsSelfContainedUpdatePackageSelected()
        {
            // net10 统一使用框架依赖包，运行时由启动器按 runtime 文件夹/runtime zip/系统运行时解析。
            if (GetUpdateBranch() == "net10") return false;

            try
            {
                var configured = MainWindow.Settings?.Startup?.UpdatePackageRuntime ?? UpdatePackageRuntime.Auto;
                if (configured == UpdatePackageRuntime.SelfContained) return true;
                if (configured == UpdatePackageRuntime.FrameworkDependent) return false;
            }
            catch
            {
            }
            return false;
        }

        /// <summary>当前应使用的更新分支（net6 / net10）。</summary>
        public static string GetUpdateBranch()
        {
            UpdatePackageDotNetVersion configured = UpdatePackageDotNetVersion.Auto;
            try
            {
                configured = MainWindow.Settings?.Startup?.UpdatePackageDotNetVersion ?? UpdatePackageDotNetVersion.Auto;
            }
            catch
            {
            }

            if (configured == UpdatePackageDotNetVersion.Net6) return "net6";
            if (configured == UpdatePackageDotNetVersion.Net10) return "net10";

#if NET10_0_OR_GREATER
            return "net10";
#else
            return "net6";
#endif
        }

        internal static bool UsesPolicyControlledUpdates(string version)
        {
            if (!TryParseReleaseVersion(version, out Version baseVersion, out string preReleaseChannel, out _))
                return false;
            if (!string.IsNullOrEmpty(preReleaseChannel))
                return baseVersion.CompareTo(PolicyControlledPrereleaseBaseVersion) >= 0;
            return CompareReleaseVersions(version, PolicyControlledMinimumVersion) >= 0;
        }

        internal static bool CurrentBuildUsesPolicyControlledUpdates()
        {
            return UsesPolicyControlledUpdates(GetCurrentReleaseVersion());
        }

        private static bool IsRunningNet10Build()
        {
#if NET10_0_OR_GREATER
            return true;
#else
            return false;
#endif
        }

        internal static bool IsRuntimeRepairRequiredFor(bool runningNet10Build, string selectedBranch)
        {
            return !runningNet10Build &&
                   string.Equals(selectedBranch, "net10", StringComparison.OrdinalIgnoreCase);
        }

        public static bool IsRuntimeRepairRequired()
        {
            return IsRuntimeRepairRequiredFor(IsRunningNet10Build(), GetUpdateBranch());
        }

        private static bool IsNet6UpdateBranchSelected()
        {
            return GetUpdateBranch() == "net6";
        }

        internal static UpdateChannel GetEffectiveUpdateChannel(UpdateChannel channel)
        {
            if (GetUpdateBranch() == "net6")
                return UpdateChannel.Release;
            return channel;
        }

        private static string GetChannelUpdateBranch(UpdateChannel channel)
        {
            if (channel == UpdateChannel.Release)
                return GetUpdateBranch() == "net10" ? "stable" : "net6";
            if (IsNet6UpdateBranchSelected())
                return "net6";
            return channel == UpdateChannel.Beta ? "beta" : "preview";
        }

        private static string GetUpdatePackageRuntimeSuffix()
        {
            return GetUpdateBranch() == "net10" ? "-net10" : "";
        }

        private static string GetUpdatePackageSuffix(
            UpdatePackageArchitecture architecture,
            bool isSelfContained,
            bool includeRuntimeSuffix = true)
        {
            string runtimeSuffix = includeRuntimeSuffix ? GetUpdatePackageRuntimeSuffix() : "";
            bool isNet6 = GetUpdateBranch() == "net6";
            string suffix = isSelfContained
                ? (architecture == UpdatePackageArchitecture.X86
                    ? "-x86-selfcontained"
                    : architecture == UpdatePackageArchitecture.Arm64
                        ? "-arm64-selfcontained"
                        : "-x64-selfcontained")
                : (architecture == UpdatePackageArchitecture.X64
                    ? "-x64"
                    : architecture == UpdatePackageArchitecture.Arm64
                        ? "-arm64"
                        : architecture == UpdatePackageArchitecture.X86
                            ? (isNet6 ? "" : "-x86")
                            : "-x64");
            return suffix + runtimeSuffix;
        }

        private static string BuildUpdateZipFileName(
            string version,
            UpdatePackageArchitecture architecture,
            bool isSelfContained,
            bool includeRuntimeSuffix)
        {
            var v = NormalizeVersionForUpdate(version);
            return $"InkCanvasForClass.CE.{v}{GetUpdatePackageSuffix(architecture, isSelfContained, includeRuntimeSuffix)}.zip";
        }

        private static string NormalizeVersionForUpdate(string version)
        {
            if (string.IsNullOrWhiteSpace(version)) return version;
            return version.Trim().TrimStart('v', 'V');
        }

        internal static bool TryParseReleaseVersion(
            string value,
            out Version baseVersion,
            out string preReleaseChannel,
            out int preReleaseSequence)
        {
            baseVersion = null;
            preReleaseChannel = null;
            preReleaseSequence = 0;
            Match match = ReleaseVersionPattern.Match((value ?? string.Empty).Trim());
            if (!match.Success || !Version.TryParse(match.Groups["base"].Value, out baseVersion))
                return false;
            if (match.Groups["channel"].Success)
            {
                preReleaseChannel = match.Groups["channel"].Value.ToLowerInvariant();
                if (!int.TryParse(match.Groups["sequence"].Value, out preReleaseSequence) ||
                    preReleaseSequence <= 0)
                {
                    return false;
                }
            }
            return true;
        }

        internal static int CompareReleaseVersions(string left, string right)
        {
            bool leftParsed = TryParseReleaseVersion(left, out Version leftBase, out string leftChannel, out int leftSequence);
            bool rightParsed = TryParseReleaseVersion(right, out Version rightBase, out string rightChannel, out int rightSequence);
            if (!leftParsed || !rightParsed)
                return StringComparer.OrdinalIgnoreCase.Compare(
                    NormalizeVersionForUpdate(left),
                    NormalizeVersionForUpdate(right));

            int baseComparison = leftBase.CompareTo(rightBase);
            if (baseComparison != 0) return baseComparison;

            bool leftStable = string.IsNullOrEmpty(leftChannel);
            bool rightStable = string.IsNullOrEmpty(rightChannel);
            if (leftStable != rightStable)
                return leftStable ? 1 : -1;
            if (leftStable)
                return 0;

            int sequenceComparison = leftSequence.CompareTo(rightSequence);
            if (sequenceComparison != 0) return sequenceComparison;
            return StringComparer.OrdinalIgnoreCase.Compare(leftChannel, rightChannel);
        }

        internal static string GetCurrentReleaseVersion()
        {
            try
            {
                string installedVersion = InstalledVersionManager.GetCurrentRuntimeVersion(
                    App.InstallRootPath,
                    AppContext.BaseDirectory);
                if (!string.IsNullOrWhiteSpace(installedVersion))
                    return installedVersion;
            }
            catch
            {
            }

            try
            {
                string informationalVersion = Assembly.GetExecutingAssembly()
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                    .InformationalVersion;
                if (!string.IsNullOrWhiteSpace(informationalVersion))
                {
                    string candidate = AppVersionFormatter.GetReleaseTag(informationalVersion);
                    if (TryParseReleaseVersion(candidate, out _, out _, out _))
                        return NormalizeVersionForUpdate(candidate);
                }
            }
            catch
            {
            }

            return Assembly.GetExecutingAssembly().GetName().Version.ToString();
        }

        public static string AppendUpdatePackageSuffixBeforeZipExtension(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;

            UpdatePackageArchitecture architecture = GetUpdatePackageArchitecture();
            bool isSelfContained = IsSelfContainedUpdatePackageSelected();
            string suffix = GetUpdatePackageSuffix(architecture, isSelfContained);
            if (suffix.Length == 0) return url;

            int query = url.IndexOf('?');
            string pathPart = query >= 0 ? url.Substring(0, query) : url;
            string qs = query >= 0 ? url.Substring(query) : "";
            const string ext = ".zip";
            int idx = pathPart.LastIndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return url;
            var basePart = pathPart.Substring(0, idx);
            if (basePart.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) return url;
            return basePart + suffix + ext + qs;
        }

        public static string GetUpdateZipFileName(string version)
        {
            UpdatePackageArchitecture architecture = GetUpdatePackageArchitecture();
            bool isSelfContained = IsSelfContainedUpdatePackageSelected();
            return BuildUpdateZipFileName(version, architecture, isSelfContained, true);
        }

        public static string GetUpdateDownloadStatusFilePath(string version)
        {
            var v = NormalizeVersionForUpdate(version);
            UpdatePackageArchitecture architecture = GetUpdatePackageArchitecture();
            string arch = "_" + GetUpdateArchitectureToken(architecture);
            string runtime = IsSelfContainedUpdatePackageSelected() ? "_selfcontained" : "";
            string name = $"DownloadV{v}{arch}{runtime}Status.txt";
            return Path.Combine(UpdateCachePath, name);
        }

        internal static bool IsSafeUpdatePackageFileName(string packageName)
        {
            if (string.IsNullOrWhiteSpace(packageName)) return false;
            if (!packageName.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return false;
            if (packageName.IndexOf('/') >= 0 || packageName.IndexOf('\\') >= 0) return false;
            if (packageName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return false;
            return string.Equals(Path.GetFileName(packageName), packageName, StringComparison.OrdinalIgnoreCase);
        }

        private static string GetPersistedPackageNameFilePath(string version)
        {
            var v = NormalizeVersionForUpdate(version);
            string arch = GetUpdateArchitectureToken();
            string runtime = IsSelfContainedUpdatePackageSelected() ? "_selfcontained" : "";
            string name = $"DownloadV{v}_{arch}{runtime}PackageName.txt";
            return Path.Combine(UpdateCachePath, name);
        }

        private static void SavePersistedPackageName(string version, string packageName)
        {
            if (!IsSafeUpdatePackageFileName(packageName)) return;
            Directory.CreateDirectory(UpdateCachePath);
            File.WriteAllText(GetPersistedPackageNameFilePath(version), packageName, new UTF8Encoding(false));
        }

        private static bool TryReadPersistedPackageName(string version, out string packageName)
        {
            packageName = null;
            try
            {
                string path = GetPersistedPackageNameFilePath(version);
                if (!File.Exists(path)) return false;
                string configured = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (!IsSafeUpdatePackageFileName(configured)) return false;
                packageName = configured;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void DeletePersistedPackageName(string version)
        {
            try
            {
                string path = GetPersistedPackageNameFilePath(version);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }

        public static string GetLocalUpdateZipFilePath(string version)
        {
            if (TryReadPersistedPackageName(version, out string mappedPackageName))
                return Path.Combine(UpdateCachePath, mappedPackageName);
            return Path.Combine(UpdateCachePath, GetUpdateZipFileName(version));
        }

        private static bool ContainsRuntimeMarker(string text, string runtime, string displayVersion)
        {
            if (string.IsNullOrWhiteSpace(text)) return false;
            return Regex.IsMatch(
                text,
                $@"(?i)(?:\.NET\s*{Regex.Escape(displayVersion)}(?![0-9])|(?:^|[-_./]){Regex.Escape(runtime)}(?:[-_.?/#]|$))");
        }

        internal static bool ReleaseTitleExplicitlyTargetsNet10(JToken release)
        {
            string title = release?["name"]?.ToString();
            return ContainsRuntimeMarker(title, "net10", "10") &&
                   !ContainsRuntimeMarker(title, "net6", "6");
        }

        private static bool HasNet10MarkedZipAsset(JToken assets)
        {
            if (assets == null || !assets.Any()) return false;
            return assets.Any(a =>
            {
                string name = a["name"]?.ToString();
                return !string.IsNullOrEmpty(name) &&
                       Regex.IsMatch(name, @"-net10\.zip$", RegexOptions.IgnoreCase);
            });
        }

        private static bool HasUnifiedManifestAsset(JToken assets)
        {
            if (assets == null || !assets.Any()) return false;
            return assets.Any(a =>
            {
                string name = a["name"]?.ToString();
                return !string.IsNullOrEmpty(name) &&
                       Regex.IsMatch(
                           name,
                           @"^InkCanvasForClass\.CE\..+\.manifest\.json$",
                           RegexOptions.IgnoreCase);
            });
        }

        internal static string PickBrowserDownloadUrlFromRelease(JToken release)
        {
            if (release == null) return null;
            string version = release["tag_name"]?.ToString();
            if (string.IsNullOrWhiteSpace(version)) return null;

            JToken assets = release["assets"];
            bool hasNet10MarkedAsset = HasNet10MarkedZipAsset(assets);
            bool titleTargetsNet10 = ReleaseTitleExplicitlyTargetsNet10(release);
            bool allowLegacyUnmarkedAssets = GetUpdateBranch() == "net10"
                ? !hasNet10MarkedAsset && titleTargetsNet10
                : hasNet10MarkedAsset || !titleTargetsNet10;

            return PickBrowserDownloadUrlFromAssets(assets, version, allowLegacyUnmarkedAssets);
        }

        internal static string PickBrowserDownloadUrlFromAssets(JToken assets, string version, bool allowLegacyUnmarkedAssets = false)
        {
            if (assets == null || !assets.Any()) return null;

            UpdatePackageArchitecture architecture = GetUpdatePackageArchitecture();
            bool isSelfContained = IsSelfContainedUpdatePackageSelected();
            bool isNet10 = GetUpdateBranch() == "net10";
            string expectedName = BuildUpdateZipFileName(version, architecture, isSelfContained, true);
            string branchFallbackName = isSelfContained
                ? BuildUpdateZipFileName(version, architecture, false, true)
                : null;
            string legacyExpectedName = BuildUpdateZipFileName(version, architecture, isSelfContained, false);
            string legacyFallbackName = isSelfContained
                ? BuildUpdateZipFileName(version, architecture, false, false)
                : null;

            string fallbackUrl = null;
            string legacyExpectedUrl = null;
            string legacyFallbackUrl = null;
            bool canUseCurrentNames = isNet10 || allowLegacyUnmarkedAssets;
            foreach (JToken a in assets)
            {
                string name = a["name"]?.ToString();
                string url = a["browser_download_url"]?.ToString();
                if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(url)) continue;
                if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;

                if (canUseCurrentNames)
                {
                    if (string.Equals(name, expectedName, StringComparison.OrdinalIgnoreCase)) return url;
                    if (branchFallbackName != null &&
                        string.Equals(name, branchFallbackName, StringComparison.OrdinalIgnoreCase))
                    {
                        fallbackUrl = url;
                    }
                }

                if (allowLegacyUnmarkedAssets)
                {
                    if (string.Equals(name, legacyExpectedName, StringComparison.OrdinalIgnoreCase))
                        legacyExpectedUrl = url;
                    if (legacyFallbackName != null &&
                        string.Equals(name, legacyFallbackName, StringComparison.OrdinalIgnoreCase))
                        legacyFallbackUrl = url;
                }
            }
            return fallbackUrl ?? legacyExpectedUrl ?? legacyFallbackUrl;
        }

        // 线路组结构体（包含版本、下载、日志地址）
        public class UpdateLineGroup
        {
            public string GroupName { get; set; } // 组名
            public string VersionUrl { get; set; } // 版本检测地址
            public string DownloadUrlFormat { get; set; } // 下载地址格式（带{0}占位符）
            public string LogUrl { get; set; } // 更新日志地址
            public bool IsDirectDownloadUrl { get; set; }
            // 支持 ZIP Range 的源才进入哈希增量阶段，其他源只参与完整包回退。
            public bool SupportsIncrementalDownload { get; set; }
            public string PolicyReleaseTag { get; set; }
            public bool IsPolicyControlled { get; set; }
            public UpdatePolicySeverity? PolicySeverity { get; set; }
            public string PolicyReason { get; set; }
            public DateTimeOffset? PolicyDeadline { get; set; }
        }

        // 通道-线路组映射。.NET 10 的三个通道都放在 community，仅通过独立分支指向当前版本；
        // community-beta 只保留稳定版，供仍使用旧通道逻辑的客户端先迁移到新正式版。
        public static readonly Dictionary<UpdateChannel, List<UpdateLineGroup>> ChannelLineGroups =
            new Dictionary<UpdateChannel, List<UpdateLineGroup>>
            {
                { UpdateChannel.Release, BuildChannelLineGroups("InkCanvasForClass/community-release", "stable") },
                { UpdateChannel.Preview, BuildChannelLineGroups("InkCanvasForClass/community-release", "preview") },
                { UpdateChannel.Beta, BuildChannelLineGroups("InkCanvasForClass/community-release", "beta") }
            };

        internal static List<UpdateLineGroup> BuildChannelLineGroups(string repository, string branch)
        {
            string github = $"https://github.com/{repository}";
            string raw = $"https://raw.githubusercontent.com/{repository}";
            string cnb = $"https://cnb.cool/{repository}";
            string downloadPath = "releases/download/{0}/InkCanvasForClass.CE.{0}.zip";
            string versionPath = $"{branch}/AutomaticUpdateVersionControl.txt";
            string logPath = $"{branch}/UpdateLog.md";
            return new List<UpdateLineGroup>
            {
                new UpdateLineGroup
                {
                    GroupName = "GitHub主线",
                    VersionUrl = $"{github}/raw/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"{github}/{downloadPath}",
                    LogUrl = $"{github}/raw/refs/heads/{logPath}",
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "cnb",
                    VersionUrl = $"{cnb}/-/git/raw/{versionPath}",
                    DownloadUrlFormat = $"{cnb}/-/releases/download/{{0}}/InkCanvasForClass.CE.{{0}}.zip",
                    LogUrl = $"{cnb}/-/git/raw/{logPath}",
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "gh-proxy",
                    VersionUrl = $"https://gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://gh-proxy.org/{raw}/refs/heads/{logPath}",
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "hk.gh-proxy",
                    VersionUrl = $"https://hk.gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://hk.gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://hk.gh-proxy.org/{raw}/refs/heads/{logPath}",
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "cdn.gh-proxy",
                    VersionUrl = $"https://cdn.gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://cdn.gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://cdn.gh-proxy.org/{raw}/refs/heads/{logPath}",
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "edgeone.gh-proxy",
                    VersionUrl = $"https://edgeone.gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://edgeone.gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://edgeone.gh-proxy.org/{raw}/refs/heads/{logPath}",
                    SupportsIncrementalDownload = true
                }
            };
        }

        // 区块任务结构体（移到类体内）
        private class BlockTask
        {
            public int Index;
            public long Start;
            public long End;
            public int RetryCount;
        }

        // 检测URL延迟
        private static async Task<long> GetUrlDelay(string url)
        {
            try
            {
                // 检测是否为Windows 7
                var osVersion = Environment.OSVersion;
                bool isWindows7 = osVersion.Version.Major == 6 && osVersion.Version.Minor == 1;

                if (isWindows7)
                {
                    // Windows 7使用特殊配置
                    using (var handler = new HttpClientHandler())
                    {
                        // 配置HttpClientHandler以支持Windows 7
                        handler.ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
                            // 只放行"已构建链但系统报 RemoteCertificateChainErrors（含过期/未吊销检查受限）"；
                            // 链不信任、主机名不匹配、UntrustedRoot 等严格错误继续走系统校验，
                            // 避免 MITM 在客户端网络内任意注入"更新包"。
                            sslPolicyErrors == System.Net.Security.SslPolicyErrors.None
                            || sslPolicyErrors == System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors;

                        using (var client = new HttpClient(handler))
                        {
                            client.Timeout = TimeSpan.FromSeconds(5);
                            var sw = Stopwatch.StartNew();
                            var resp = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
                            sw.Stop();
                            if (resp.IsSuccessStatusCode)
                                return sw.ElapsedMilliseconds;
                        }
                    }
                }
                else
                {
                    // 其他Windows版本使用标准配置
                    using (var client = new HttpClient())
                    {
                        client.Timeout = TimeSpan.FromSeconds(5);
                        var sw = Stopwatch.StartNew();
                        var resp = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
                        sw.Stop();
                        if (resp.IsSuccessStatusCode)
                            return sw.ElapsedMilliseconds;
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            return -1;
        }

        // 检测线路组延迟，返回最快组（保持向后兼容）
        private static async Task<UpdateLineGroup> GetFastestLineGroup(UpdateChannel channel)
        {
            var availableGroups = await GetAvailableLineGroupsOrdered(channel);
            return availableGroups.Count > 0 ? availableGroups[0] : null;
        }

        // 获取所有可用线路组，按延迟排序
        public static async Task<List<UpdateLineGroup>> GetAvailableLineGroupsOrdered(UpdateChannel channel)
        {
            var cached = TryGetCachedOrderedGroups(channel);
            if (cached != null) return cached;
            var groups = GetChannelLineGroupsForCurrentBranch(channel);
            if (UsesPolicyControlledUpdates(GetCurrentReleaseVersion()))
            {
                LogHelper.WriteLogToFile("AutoUpdate | 策略控制版本直接使用策略线路组，跳过测速过滤");
                CacheOrderedGroups(channel, groups);
                return new List<UpdateLineGroup>(groups);
            }

            LogHelper.WriteLogToFile($"AutoUpdate | 开始并发检测通道 {channel} 下所有线路组延迟...");

            var testTasks = new List<Task<(UpdateLineGroup group, long delay)>>();
            foreach (var group in groups)
            {
                var testUrl = GetLineGroupTestUrl(group);

                if (string.IsNullOrEmpty(testUrl))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 缺少可用测速地址，跳过", LogHelper.LogType.Warning);
                    continue;
                }

                testTasks.Add(MeasureLineGroupDelayAsync(group, testUrl));
            }

            var availableGroups = new List<(UpdateLineGroup group, long delay)>();
            var testResults = await Task.WhenAll(testTasks);

            foreach (var result in testResults)
            {
                var group = result.group;
                var delay = result.delay;
                if (delay >= 0)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 延迟: {delay}ms");
                    availableGroups.Add((group, delay));
                }
                else
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 不可用", LogHelper.LogType.Warning);
                }
            }

            // 按延迟排序，延迟最小的排在前面
            var orderedGroups = availableGroups
                .OrderBy(x => x.delay)
                .Select(x => x.group)
                .ToList();

            if (orderedGroups.Count > 0)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 找到 {orderedGroups.Count} 个可用线路组，按延迟排序:");
                for (int i = 0; i < orderedGroups.Count; i++)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | {i + 1}. {orderedGroups[i].GroupName}");
                }
            }
            else
            {
                LogHelper.WriteLogToFile("AutoUpdate | 所有线路组均不可用", LogHelper.LogType.Error);
            }

            CacheOrderedGroups(channel, orderedGroups);
            return orderedGroups;
        }

        private static string GetLineGroupTestUrl(UpdateLineGroup group)
        {
            return group?.VersionUrl;
        }

        private static async Task<(UpdateLineGroup group, long delay)> MeasureLineGroupDelayAsync(UpdateLineGroup group, string testUrl)
        {
            var delay = await GetUrlDelay(testUrl);
            return (group, delay);
        }

        // 缓存按延迟排序后的线路组，避免短时间内重复测速；按通道 + .NET 分支区分
        private static readonly Dictionary<string, (List<UpdateLineGroup> groups, DateTime cachedAt)> _orderedGroupsCache
            = new Dictionary<string, (List<UpdateLineGroup>, DateTime)>();
        private static readonly TimeSpan _orderedGroupsCacheTtl = TimeSpan.FromMinutes(15);

        internal static List<UpdateLineGroup> GetChannelLineGroupsForCurrentBranch(UpdateChannel channel)
        {
            if (UsesPolicyControlledUpdates(GetCurrentReleaseVersion()))
                return BuildPolicyControlledLineGroups();

            if (TryGetUpdateRepositoryOverride(out string repository))
            {
                string branch = GetChannelUpdateBranch(channel);
                string repositoryUrl = $"https://github.com/{repository}";
                return new List<UpdateLineGroup>
                {
                    new UpdateLineGroup
                    {
                        GroupName = "GitHub主线（测试仓库）",
                        VersionUrl = $"{repositoryUrl}/raw/refs/heads/{branch}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = $"{repositoryUrl}/releases/download/{{0}}/InkCanvasForClass.CE.{{0}}.zip",
                        LogUrl = $"{repositoryUrl}/raw/refs/heads/{branch}/UpdateLog.md",
                        SupportsIncrementalDownload = true
                    }
                };
            }

            return BuildChannelLineGroups(
                GetGithubReleaseRepository(channel),
                GetChannelUpdateBranch(channel));
        }

        internal static List<UpdateLineGroup> BuildPolicyControlledLineGroups(string releaseTag = null)
        {
            string downloadPath = string.IsNullOrWhiteSpace(releaseTag)
                ? "releases/download/{0}/InkCanvasForClass.CE.{0}.zip"
                : "releases/download/" + Uri.EscapeDataString(releaseTag) +
                  "/InkCanvasForClass.CE.{0}.zip";
            return new List<UpdateLineGroup>
            {
                new UpdateLineGroup
                {
                    GroupName = "GitHub主线",
                    DownloadUrlFormat = "https://github.com/InkCanvasForClass/community-release/" + downloadPath,
                    PolicyReleaseTag = releaseTag,
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "CNB",
                    DownloadUrlFormat = "https://cnb.cool/InkCanvasForClass/community-release/-/" + downloadPath,
                    PolicyReleaseTag = releaseTag,
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "gh-proxy",
                    DownloadUrlFormat = "https://gh-proxy.org/https://github.com/InkCanvasForClass/community-release/" + downloadPath,
                    PolicyReleaseTag = releaseTag,
                    SupportsIncrementalDownload = true
                },
                new UpdateLineGroup
                {
                    GroupName = "hk.gh-proxy",
                    DownloadUrlFormat = "https://hk.gh-proxy.org/https://github.com/InkCanvasForClass/community-release/" + downloadPath,
                    PolicyReleaseTag = releaseTag,
                    SupportsIncrementalDownload = true
                }
            };
        }

        internal static List<UpdateLineGroup> BuildDownloadGroupOrder(
            UpdateLineGroup primaryGroup,
            IEnumerable<UpdateLineGroup> availableGroups)
        {
            var orderedGroups = new List<UpdateLineGroup>();

            void AddGroup(UpdateLineGroup group)
            {
                if (group == null) return;
                if (orderedGroups.Any(existing =>
                        string.Equals(existing.GroupName, group.GroupName, StringComparison.OrdinalIgnoreCase) &&
                        string.Equals(existing.DownloadUrlFormat, group.DownloadUrlFormat, StringComparison.OrdinalIgnoreCase)))
                    return;
                orderedGroups.Add(group);
            }

            AddGroup(primaryGroup);
            if (availableGroups != null)
            {
                foreach (var group in availableGroups)
                    AddGroup(group);
            }

            return orderedGroups;
        }

        private static string GetOrderedGroupsCacheKey(UpdateChannel channel)
        {
            string repository = TryGetUpdateRepositoryOverride(out string configuredRepository)
                ? configuredRepository
                : "upstream";
            return $"{channel}:{GetUpdateBranch()}:{repository}";
        }

        private static List<UpdateLineGroup> TryGetCachedOrderedGroups(UpdateChannel channel)
        {
            lock (_orderedGroupsCache)
            {
                if (_orderedGroupsCache.TryGetValue(GetOrderedGroupsCacheKey(channel), out var entry) &&
                    entry.groups != null && entry.groups.Count > 0 &&
                    DateTime.UtcNow - entry.cachedAt < _orderedGroupsCacheTtl)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 复用线路组延迟检测缓存（{entry.groups.Count} 个）");
                    return new List<UpdateLineGroup>(entry.groups);
                }
                return null;
            }
        }

        private static void CacheOrderedGroups(UpdateChannel channel, List<UpdateLineGroup> groups)
        {
            lock (_orderedGroupsCache)
            {
                _orderedGroupsCache[GetOrderedGroupsCacheKey(channel)] = (new List<UpdateLineGroup>(groups), DateTime.UtcNow);
            }
        }

        public static void InvalidateOrderedGroupsCache()
        {
            lock (_orderedGroupsCache)
            {
                _orderedGroupsCache.Clear();
            }
        }

        internal static string ExtractHighestVersionFromCnbPageHtml(string html)
        {
            return ExtractHighestVersionFromCnbPageHtml(html, UpdateChannel.Beta, GetUpdateBranch());
        }

        internal static string ExtractHighestVersionFromCnbPageHtml(
            string html,
            UpdateChannel channel,
            string branch)
        {
            if (string.IsNullOrEmpty(html)) return null;

            bool isNet10 = string.Equals(branch, "net10", StringComparison.OrdinalIgnoreCase);

            string highestText = null;
            foreach (Match match in Regex.Matches(
                         html,
                         @"InkCanvasForClass\.CE\.(\d+\.\d+\.\d+(?:\.\d+)?(?:-(?:beta|preview)\d+)?)([^""'<>\s]*?)(?:\.zip|\.manifest\.json)",
                         RegexOptions.IgnoreCase))
            {
                string candidate = match.Groups[1].Value;
                string qualifier = match.Groups[2].Value ?? string.Empty;
                bool isManifest = match.Value.EndsWith(".manifest.json", StringComparison.OrdinalIgnoreCase);
                bool hasNet10Marker = isManifest ||
                    qualifier.IndexOf("-net10", StringComparison.OrdinalIgnoreCase) >= 0;

                if (isNet10 && !hasNet10Marker) continue;
                if (!isNet10 && hasNet10Marker) continue;
                if (!TryParseReleaseVersion(candidate, out _, out _, out _)) continue;

                if (highestText == null || CompareReleaseVersions(candidate, highestText) > 0)
                {
                    highestText = candidate;
                }
            }
            return highestText;
        }

        private static string ExtractVersionFromHtml(string content, string fileUrl, UpdateChannel channel)
        {
            if (Uri.TryCreate(fileUrl, UriKind.Absolute, out Uri uri) &&
                string.Equals(uri.Host, "cnb.cool", StringComparison.OrdinalIgnoreCase))
            {
                return ExtractHighestVersionFromCnbPageHtml(content, channel, GetUpdateBranch());
            }

            int startPos = content.IndexOf("<table");
            if (startPos > 0)
            {
                int endPos = content.IndexOf("</table>", startPos);
                if (endPos > startPos)
                {
                    string tableContent = content.Substring(startPos, endPos - startPos);
                    var match = Regex.Match(tableContent, @"(\d+\.\d+\.\d+(\.\d+)?)");
                    if (match.Success) return match.Groups[1].Value;
                }
            }
            return null;
        }

        // 获取远程版本号
        private static async Task<string> GetRemoteVersion(string fileUrl, UpdateChannel channel = UpdateChannel.Release)
        {
            if (string.IsNullOrWhiteSpace(fileUrl)) return null;

            // 检测是否为Windows 7
            var osVersion = Environment.OSVersion;
            bool isWindows7 = osVersion.Version.Major == 6 && osVersion.Version.Minor == 1;

            if (isWindows7)
            {
                // Windows 7使用特殊配置
                using (var handler = new HttpClientHandler())
                {
                    try
                    {
                        // 配置HttpClientHandler以支持Windows 7
                        handler.ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
                            // 只放行"已构建链但系统报 RemoteCertificateChainErrors（含过期/未吊销检查受限）"；
                            // 链不信任、主机名不匹配、UntrustedRoot 等严格错误继续走系统校验，
                            // 避免 MITM 在客户端网络内任意注入"更新包"。
                            sslPolicyErrors == System.Net.Security.SslPolicyErrors.None
                            || sslPolicyErrors == System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors;

                        using (HttpClient client = new HttpClient(handler))
                        {
                            client.Timeout = RequestTimeout;
                            LogHelper.WriteLogToFile($"AutoUpdate | 发送HTTP请求到: {fileUrl}");

                            var downloadTask = client.GetAsync(fileUrl);
                            var timeoutTask = Task.Delay(RequestTimeout);

                            var completedTask = await Task.WhenAny(downloadTask, timeoutTask);
                            if (completedTask == timeoutTask)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | 请求超时 ({RequestTimeout.TotalSeconds}秒)", LogHelper.LogType.Error);
                                return null;
                            }

                            HttpResponseMessage response = await downloadTask;
                            LogHelper.WriteLogToFile($"AutoUpdate | HTTP响应状态: {response.StatusCode}");
                            response.EnsureSuccessStatusCode();

                            string content = await response.Content.ReadAsStringAsync();
                            content = content.Trim();

                            // 如果内容包含HTML（可能是GitHub页面而不是原始内容），尝试提取版本号
                            if (content.Contains("<html") || content.Contains("<!DOCTYPE"))
                            {
                                LogHelper.WriteLogToFile("AutoUpdate | 收到HTML内容而不是原始版本号 - 尝试提取版本");
                                string extractedVersion = ExtractVersionFromHtml(content, fileUrl, channel);
                                if (!string.IsNullOrEmpty(extractedVersion))
                                {
                                    content = extractedVersion;
                                    LogHelper.WriteLogToFile($"AutoUpdate | 从HTML提取版本: {content}");
                                }
                                else
                                {
                                    LogHelper.WriteLogToFile("AutoUpdate | 无法从HTML内容提取版本");
                                    return null;
                                }
                            }

                            LogHelper.WriteLogToFile($"AutoUpdate | 响应内容: {content}");
                            return content;
                        }
                    }
                    catch (HttpRequestException ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | HTTP请求错误: {ex.Message}", LogHelper.LogType.Error);
                    }
                    catch (TaskCanceledException ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 请求超时: {ex.Message}", LogHelper.LogType.Error);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 错误: {ex.Message}", LogHelper.LogType.Error);
                    }

                    return null;
                }
            }

            // 其他Windows版本使用标准配置
            using (HttpClient client = new HttpClient())
            {
                try
                {
                    client.Timeout = RequestTimeout;
                    LogHelper.WriteLogToFile($"AutoUpdate | 发送HTTP请求到: {fileUrl}");

                    var downloadTask = client.GetAsync(fileUrl);
                    var timeoutTask = Task.Delay(RequestTimeout);

                    var completedTask = await Task.WhenAny(downloadTask, timeoutTask);
                    if (completedTask == timeoutTask)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 请求超时 ({RequestTimeout.TotalSeconds}秒)", LogHelper.LogType.Error);
                        return null;
                    }

                    HttpResponseMessage response = await downloadTask;
                    LogHelper.WriteLogToFile($"AutoUpdate | HTTP响应状态: {response.StatusCode}");
                    response.EnsureSuccessStatusCode();

                    string content = await response.Content.ReadAsStringAsync();
                    content = content.Trim();

                    // 如果内容包含HTML（可能是GitHub页面而不是原始内容），尝试提取版本号
                    if (content.Contains("<html") || content.Contains("<!DOCTYPE"))
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 收到HTML内容而不是原始版本号 - 尝试提取版本");
                        string extractedVersion = ExtractVersionFromHtml(content, fileUrl, channel);
                        if (!string.IsNullOrEmpty(extractedVersion))
                        {
                            content = extractedVersion;
                            LogHelper.WriteLogToFile($"AutoUpdate | 从HTML提取版本: {content}");
                        }
                        else
                        {
                            LogHelper.WriteLogToFile("AutoUpdate | 无法从HTML内容提取版本");
                            return null;
                        }
                    }

                    LogHelper.WriteLogToFile($"AutoUpdate | 响应内容: {content}");
                    return content;
                }
                catch (HttpRequestException ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | HTTP请求错误: {ex.Message}", LogHelper.LogType.Error);
                }
                catch (TaskCanceledException ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 请求超时: {ex.Message}", LogHelper.LogType.Error);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 错误: {ex.Message}", LogHelper.LogType.Error);
                }

                return null;
            }
        }

        // 通过GitHub API获取指定版本的Release信息
        private static async Task<(string version, string downloadUrl, string releaseNotes, DateTime? releaseTime)> GetGithubReleaseByVersion(string targetVersion, UpdateChannel channel)
        {
            try
            {
                string apiUrl = GetGithubReleasesApiUrl(channel);
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "ICC-CE Auto Updater");
                    client.Timeout = RequestTimeout;
                    LogHelper.WriteLogToFile("AutoUpdate | 使用GitHub API调用");
                    var response = await client.GetStringAsync(apiUrl);
                    var releases = JArray.Parse(response);

                    foreach (var release in releases)
                    {
                        if (!IsGithubReleaseEligibleForCurrentChannel(release, channel))
                            continue;

                        string version = release["tag_name"]?.ToString();
                        if (version == targetVersion || version == $"v{targetVersion}" || version == $"V{targetVersion}")
                        {
                            string releaseNotes = release["body"]?.ToString();
                            string downloadUrl = PickBrowserDownloadUrlFromRelease(release);

                            // 解析发布时间
                            DateTime? releaseTime = null;
                            if (release["published_at"] != null && DateTime.TryParse(release["published_at"].ToString(), out DateTime parsedTime))
                            {
                                releaseTime = parsedTime;
                            }

                            return (version, downloadUrl, releaseNotes, releaseTime);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | GitHub Releases API 获取版本 {targetVersion} 失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            return (null, null, null, null);
        }

        internal static UpdateChannel? TryGetGithubReleaseChannelMarker(JToken release)
        {
            string body = release?["body"]?.ToString();
            if (string.IsNullOrWhiteSpace(body)) return null;
            Match match = Regex.Match(
                body,
                @"<!--\s*icc-update-channel:\s*(stable|beta|preview)\s*-->",
                RegexOptions.IgnoreCase);
            if (!match.Success) return null;
            switch (match.Groups[1].Value.ToLowerInvariant())
            {
                case "stable":
                    return UpdateChannel.Release;
                case "beta":
                    return UpdateChannel.Beta;
                case "preview":
                    return UpdateChannel.Preview;
                default:
                    return null;
            }
        }

        internal static bool IsGithubReleaseEligibleForCurrentChannel(JToken release, UpdateChannel channel)
        {
            if (release == null) return false;
            if (release["draft"]?.Value<bool>() == true) return false;

            bool isPrerelease = release["prerelease"]?.Value<bool>() == true;
            string body = release["body"]?.ToString();
            bool hasChannelMarker = !string.IsNullOrWhiteSpace(body) &&
                                    body.IndexOf("<!-- icc-update-channel:", StringComparison.OrdinalIgnoreCase) >= 0;
            UpdateChannel? markedChannel = TryGetGithubReleaseChannelMarker(release);
            if (hasChannelMarker && !markedChannel.HasValue)
                return false;

            if (markedChannel.HasValue)
            {
                if (markedChannel.Value != channel) return false;
                if (channel == UpdateChannel.Release && isPrerelease) return false;
                if (channel != UpdateChannel.Release && !isPrerelease) return false;
            }
            else
            {
                // 旧预发布没有独立通道标记，不能直接进入 Beta/Preview。
                // 无标记的稳定版仍兼容正式通道历史版本。
                if (channel != UpdateChannel.Release || isPrerelease) return false;
            }

            string version = release["tag_name"]?.ToString();
            if (string.IsNullOrWhiteSpace(version)) return false;

            string downloadUrl = PickBrowserDownloadUrlFromRelease(release);
            bool allowManifestMatch = GetUpdateBranch() == "net10" &&
                                      HasUnifiedManifestAsset(release["assets"]) &&
                                      (HasNet10MarkedZipAsset(release["assets"]) ||
                                       ReleaseTitleExplicitlyTargetsNet10(release));
            return !string.IsNullOrWhiteSpace(downloadUrl) || allowManifestMatch;
        }

        // 通过GitHub API获取最新Release信息
        private static async Task<(string version, string downloadUrl, string releaseNotes, DateTime? releaseTime)> GetLatestGithubRelease(UpdateChannel channel)
        {
            try
            {
                string apiUrl = GetGithubReleasesApiUrl(channel) + "?per_page=30";
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "ICC-CE Auto Updater");
                    client.Timeout = RequestTimeout;
                    LogHelper.WriteLogToFile($"AutoUpdate | 使用GitHub API调用: {apiUrl}");
                    var response = await client.GetStringAsync(apiUrl);
                    var releases = JArray.Parse(response);

                    string bestVersion = null;
                    string bestDownloadUrl = null;
                    string bestReleaseNotes = null;
                    DateTime? bestReleaseTime = null;

                    foreach (JToken release in releases)
                    {
                        if (!IsGithubReleaseEligibleForCurrentChannel(release, channel))
                            continue;

                        string version = release["tag_name"]?.ToString();
                        string downloadUrl = PickBrowserDownloadUrlFromRelease(release);

                        if (!TryParseReleaseVersion(version, out _, out _, out _)) continue;

                        DateTime? releaseTime = null;
                        if (release["published_at"] != null &&
                            DateTime.TryParse(release["published_at"].ToString(), out DateTime parsedTime))
                        {
                            releaseTime = parsedTime;
                        }

                        if (bestVersion == null || CompareReleaseVersions(version, bestVersion) > 0)
                        {
                            bestVersion = version;
                            bestDownloadUrl = downloadUrl;
                            bestReleaseNotes = release["body"]?.ToString();
                            bestReleaseTime = releaseTime;
                        }
                    }

                    if (bestVersion != null)
                        return (bestVersion, bestDownloadUrl, bestReleaseNotes, bestReleaseTime);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | GitHub Releases API 获取失败: {ex.Message}", LogHelper.LogType.Warning);
            }
            return (null, null, null, null);
        }

        private class SmartUpdateResult
        {
            public bool HasUpdate { get; set; }
            public string Version { get; set; }
            public string VersionId { get; set; }
            public string DownloadUrl { get; set; }
            public string Title { get; set; }
            public string ReleaseNotes { get; set; }
            public DateTime? ReleaseTime { get; set; }
        }

        private static string GetSmartUpdateChannel(UpdateChannel channel)
        {
            if (channel == UpdateChannel.Preview) return "preview";
            if (channel == UpdateChannel.Beta) return "beta";
            return "stable";
        }

        private static string GetSmartUpdateOs()
        {
            var version = Environment.OSVersion.Version;
            if (version.Major == 6 && version.Minor == 1) return "win7";
            if (version.Major >= 10) return "win10";
            return "windows";
        }

        private static JToken PickFirstToken(JToken token, params string[] names)
        {
            if (token == null) return null;
            foreach (var name in names)
            {
                var found = token.SelectTokens($"$..{name}").FirstOrDefault(t => t.Type != JTokenType.Null && t.Type != JTokenType.Undefined);
                if (found != null) return found;
            }
            return null;
        }

        private static string PickFirstString(JToken token, params string[] names)
        {
            return PickFirstToken(token, names)?.ToString();
        }

        private static bool PickFirstBool(JToken token, params string[] names)
        {
            var value = PickFirstToken(token, names);
            if (value == null) return false;
            if (value.Type == JTokenType.Boolean) return value.Value<bool>();
            var text = value.ToString();
            return string.Equals(text, "true", StringComparison.OrdinalIgnoreCase) || text == "1";
        }

        private static SmartUpdateResult ParseSmartUpdateResult(string content)
        {
            var json = JToken.Parse(content);
            DateTime? releaseTime = null;
            var releaseTimeText = PickFirstString(json, "published_at", "release_time", "created_at", "updated_at");
            if (!string.IsNullOrWhiteSpace(releaseTimeText) && DateTime.TryParse(releaseTimeText, out var parsedReleaseTime))
            {
                releaseTime = parsedReleaseTime;
            }

            string version = PickFirstString(json, "latest_version", "version", "version_name", "tag_name");
            string versionId = PickFirstString(json, "version_id", "id");
            string downloadUrl = PickFirstString(json, "download_url", "download", "url", "file_url");
            string title = PickFirstString(json, "title", "release_title");
            return new SmartUpdateResult
            {
                HasUpdate = PickFirstBool(json, "has_update", "update_available", "need_update", "available") ||
                            !string.IsNullOrWhiteSpace(versionId) ||
                            !string.IsNullOrWhiteSpace(downloadUrl),
                Version = string.IsNullOrWhiteSpace(version) ? null : version.TrimStart('v', 'V'),
                VersionId = versionId,
                DownloadUrl = downloadUrl,
                Title = title,
                ReleaseNotes = PickFirstString(json, "release_notes", "changelog", "notes", "body", "description"),
                ReleaseTime = releaseTime
            };
        }

        internal static bool IsUpdatePayloadCompatibleWithSelectedBranch(string downloadUrl, string title, string releaseNotes = null)
        {
            string branch = GetUpdateBranch();
            bool urlTargetsNet10 = ContainsRuntimeMarker(downloadUrl, "net10", "10");
            bool urlTargetsNet6 = ContainsRuntimeMarker(downloadUrl, "net6", "6");
            if (urlTargetsNet10) return branch == "net10";
            if (urlTargetsNet6) return branch == "net6";

            bool titleTargetsNet10 = ContainsRuntimeMarker(title, "net10", "10");
            bool titleTargetsNet6 = ContainsRuntimeMarker(title, "net6", "6");
            if (titleTargetsNet10 || titleTargetsNet6)
            {
                return branch == "net10"
                    ? titleTargetsNet10 && !titleTargetsNet6
                    : !titleTargetsNet10 || titleTargetsNet6;
            }

            bool notesTargetNet10 = ContainsRuntimeMarker(releaseNotes, "net10", "10");
            bool notesTargetNet6 = ContainsRuntimeMarker(releaseNotes, "net6", "6");
            return branch == "net10"
                ? notesTargetNet10 && !notesTargetNet6
                : !notesTargetNet10 || notesTargetNet6;
        }

        private static bool IsResolvedDownloadUrlCompatibleWithSelectedBranch(string downloadUrl)
        {
            bool urlTargetsNet10 = ContainsRuntimeMarker(downloadUrl, "net10", "10");
            bool urlTargetsNet6 = ContainsRuntimeMarker(downloadUrl, "net6", "6");
            return GetUpdateBranch() == "net10"
                ? urlTargetsNet10 && !urlTargetsNet6
                : !urlTargetsNet10;
        }

        private static async Task<string> ResolveSmartDownloadUrl(string versionId)
        {
            if (string.IsNullOrWhiteSpace(versionId)) return null;
            string url = $"https://dev-api.dy.ci/api/distribute/download/{Uri.EscapeDataString(versionId)}/";
            using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
            using (var client = new HttpClient(handler))
            {
                client.Timeout = RequestTimeout;
                var response = await client.GetAsync(url);
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400 && response.Headers.Location != null)
                {
                    return response.Headers.Location.IsAbsoluteUri
                        ? response.Headers.Location.ToString()
                        : new Uri(new Uri(url), response.Headers.Location).ToString();
                }

                string content = (await response.Content.ReadAsStringAsync()).Trim();
                if (Uri.IsWellFormedUriString(content, UriKind.Absolute)) return content;
                if (string.IsNullOrWhiteSpace(content)) return null;

                var json = JToken.Parse(content);
                return PickFirstString(json, "download_url", "download", "url", "file_url", "location");
            }
        }

        private static async Task<(bool handled, string remoteVersion, UpdateLineGroup lineGroup, string releaseNotes, DateTime? releaseTime)> CheckSmartUpdate(UpdateChannel channel, bool alwaysGetRemote, bool isVersionFix, bool isManualCheck)
        {
            string localVersion = GetCurrentReleaseVersion();
            if (TryGetUpdateRepositoryOverride(out _))
            {
                LogHelper.WriteLogToFile(
                    "AutoUpdate | 已配置测试更新仓库，跳过智慧更新 API 并只使用 GitHub 测试仓库",
                    LogHelper.LogType.Info);
                return (false, null, null, null, null);
            }

            string arch = GetUpdateArchitectureToken();
            string checkUrl = "https://dev-api.dy.ci/api/distribute/check/ICC-CE/" +
                              $"?token={Uri.EscapeDataString(NotificationSettings.BuiltInSoftwareToken)}" +
                              $"&version={Uri.EscapeDataString(localVersion)}" +
                              $"&os={Uri.EscapeDataString(GetSmartUpdateOs())}" +
                              $"&arch={Uri.EscapeDataString(arch)}" +
                              $"&channel={Uri.EscapeDataString(GetSmartUpdateChannel(channel))}" +
                              $"&dotnet={Uri.EscapeDataString(GetUpdateBranch())}" +
                              $"&user_id={Uri.EscapeDataString(DeviceIdentifier.GetDeviceId())}";

            using (var client = new HttpClient())
            {
                client.Timeout = RequestTimeout;
                LogHelper.WriteLogToFile($"AutoUpdate | 使用智慧更新 API 检查: {checkUrl}");
                string content = await client.GetStringAsync(checkUrl);
                var result = ParseSmartUpdateResult(content);
                var group = new UpdateLineGroup
                {
                    GroupName = StartupStrings.SmartUpdate,
                    VersionUrl = checkUrl,
                    IsDirectDownloadUrl = true,
                    SupportsIncrementalDownload = true
                };

                if (!IsUpdatePayloadCompatibleWithSelectedBranch(result.DownloadUrl, result.Title, result.ReleaseNotes))
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 智慧更新结果与当前 .NET 分支 {GetUpdateBranch()} 不匹配，回退到 GitHub Release 检测",
                        LogHelper.LogType.Warning);
                    return (false, null, null, null, null);
                }

                if (!result.HasUpdate)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 智慧更新 API 返回当前已是最新");
                    return (true, null, group, result.ReleaseNotes, result.ReleaseTime);
                }

                if (string.IsNullOrWhiteSpace(result.Version))
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 智慧更新 API 未返回版本号，回退到旧逻辑", LogHelper.LogType.Warning);
                    return (false, null, null, null, null);
                }

                if (CompareReleaseVersions(result.Version, localVersion) <= 0 && !alwaysGetRemote)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 当前版本已是最新 (智慧更新 API)");
                    return (true, null, group, result.ReleaseNotes, result.ReleaseTime);
                }

                if (!isVersionFix && !isManualCheck)
                {
                    DateTime releaseTime = result.ReleaseTime ?? DateTime.Now;
                    DateTime? currentVersionReleaseTime = await GetVersionReleaseTime(localVersion, channel);
                    bool shouldPush = DeviceIdentifier.ShouldPushUpdate(result.Version, releaseTime, true, currentVersionReleaseTime, localVersion);
                    if (!shouldPush)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 根据用户优先级({DeviceIdentifier.GetUpdatePriority()})，暂不推送智慧更新 {result.Version}");
                        return (true, null, group, result.ReleaseNotes, result.ReleaseTime);
                    }
                }

                string downloadUrl = result.DownloadUrl;
                if (string.IsNullOrWhiteSpace(downloadUrl))
                {
                    downloadUrl = await ResolveSmartDownloadUrl(result.VersionId);
                }

                if (string.IsNullOrWhiteSpace(downloadUrl) ||
                    !IsResolvedDownloadUrlCompatibleWithSelectedBranch(downloadUrl))
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 智慧更新 API 未返回匹配当前 .NET 分支的下载链接，回退到旧逻辑", LogHelper.LogType.Warning);
                    return (false, null, null, null, null);
                }

                group.DownloadUrlFormat = downloadUrl;
                LogHelper.WriteLogToFile($"AutoUpdate | 智慧更新 API 发现新版本: {result.Version}");
                return (true, result.Version, group, result.ReleaseNotes, result.ReleaseTime);
            }
        }

        private static async Task<(bool handled, string remoteVersion, UpdateLineGroup lineGroup, string releaseNotes, DateTime? releaseTime)> CheckPolicyControlledUpdateAsync(
            UpdateChannel channel,
            bool alwaysGetRemote,
            bool isVersionFix,
            bool isManualCheck)
        {
            if (isVersionFix)
                return (false, null, null, null, null);

            string localVersion = GetCurrentReleaseVersion();
            string track = GetUpdateBranch();
            UpdateChannel effectiveChannel = GetEffectiveUpdateChannel(channel);
            UpdatePolicyFetchResult fetch = await UpdatePolicyClient.FetchAndEvaluateAsync(
                effectiveChannel,
                track,
                localVersion,
                DeviceIdentifier.GetDeviceId());
            foreach (string attemptError in fetch.AttemptErrors)
                LogHelper.WriteLogToFile("AutoUpdatePolicy | 来源失败: " + attemptError, LogHelper.LogType.Warning);
            if (fetch.Policy == null || fetch.Decision == null)
            {
                LogHelper.WriteLogToFile(
                    "AutoUpdatePolicy | 无法取得有效策略，按 fail-closed 停止更新发现: " + (fetch.Error ?? "unknown error"),
                    LogHelper.LogType.Error);
                return (true, null, null, null, null);
            }

            UpdatePolicyDecision decision = fetch.Decision;
            LogHelper.WriteLogToFile(
                $"AutoUpdatePolicy | source={fetch.Source ?? "unknown"}, cache={fetch.UsedCache}, revision={fetch.Policy.Revision}, status={decision.Status}, severity={decision.Severity}, manual={isManualCheck}");
            switch (decision.Status)
            {
                case UpdatePolicyDecisionStatus.UpdateAvailable:
                    if (!string.IsNullOrWhiteSpace(decision.TargetRuntime) &&
                        !string.Equals(decision.TargetRuntime, track, StringComparison.OrdinalIgnoreCase))
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdatePolicy | 拒绝跨运行时策略目标: currentTrack={track}, targetRuntime={decision.TargetRuntime}",
                            LogHelper.LogType.Error);
                        return (true, null, null, null, null);
                    }
                    bool manifestValid = await UpdatePolicyClient.VerifyReleaseManifestAsync(
                        decision.Version,
                        decision.Package);
                    if (!manifestValid)
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdatePolicy | 目标 {decision.Version} 的 manifest SHA-256 校验失败，拒绝更新",
                            LogHelper.LogType.Error);
                        return (true, null, null, null, null);
                    }
                    List<UpdateLineGroup> groups = BuildPolicyControlledLineGroups(decision.Package.ReleaseTag);
                    foreach (UpdateLineGroup group in groups)
                    {
                        group.IsPolicyControlled = true;
                        group.PolicySeverity = decision.Severity;
                        group.PolicyReason = decision.Reason;
                        group.PolicyDeadline = decision.Deadline;
                    }
                    LogHelper.WriteLogToFile(
                        $"AutoUpdatePolicy | 选择下一跳 {localVersion} -> {decision.Version}, severity={decision.Severity}, reason={decision.Reason ?? ""}");
                    return (
                        true,
                        decision.Version,
                        groups.FirstOrDefault(),
                        decision.Reason,
                        decision.Deadline?.UtcDateTime);
                case UpdatePolicyDecisionStatus.UpToDate:
                    return (
                        true,
                        null,
                        new UpdateLineGroup
                        {
                            GroupName = "Policy",
                            IsPolicyControlled = true,
                            PolicySeverity = decision.Severity
                        },
                        null,
                        null);
                default:
                    LogHelper.WriteLogToFile(
                        $"AutoUpdatePolicy | 策略未给出可执行更新: {decision.Status}: {decision.Error ?? decision.Reason ?? ""}",
                        decision.Status == UpdatePolicyDecisionStatus.NotInRollout
                            ? LogHelper.LogType.Info
                            : LogHelper.LogType.Warning);
                    return (
                        true,
                        null,
                        new UpdateLineGroup
                        {
                            GroupName = "Policy",
                            IsPolicyControlled = true,
                            PolicySeverity = decision.Severity,
                            PolicyReason = decision.Reason
                        },
                        null,
                        null);
            }
        }

        // 主要的更新检测方法（优先检测延迟，失败时自动切换线路组）
        // 仅检测新版本时用GitHub API，实际下载时只用线路组
        public static async Task<(string remoteVersion, UpdateLineGroup lineGroup, string releaseNotes)> CheckForUpdates(UpdateChannel channel = UpdateChannel.Release, bool alwaysGetRemote = false, bool isVersionFix = false, bool isManualCheck = false)
        {
            try
            {
                // 记录更新检查时间
                DeviceIdentifier.RecordUpdateCheck();

                string localVersion = GetCurrentReleaseVersion();
                LogHelper.WriteLogToFile($"AutoUpdate | 本地版本: {localVersion}");
                LogHelper.WriteLogToFile($"AutoUpdate | 设备ID: {DeviceIdentifier.GetDeviceId()}");
                LogHelper.WriteLogToFile($"AutoUpdate | 更新优先级: {DeviceIdentifier.GetUpdatePriority()}");

                if (UsesPolicyControlledUpdates(localVersion))
                {
                    var policyUpdate = await CheckPolicyControlledUpdateAsync(
                        channel,
                        alwaysGetRemote,
                        isVersionFix,
                        isManualCheck);
                    if (policyUpdate.handled)
                        return (policyUpdate.remoteVersion, policyUpdate.lineGroup, policyUpdate.releaseNotes);
                }

                bool runtimeRepairRequired = IsRuntimeRepairRequired();
                if (runtimeRepairRequired)
                {
                    LogHelper.WriteLogToFile(
                        "AutoUpdate | 检测到当前为 net6 构建但选择了 net10 更新分支，强制执行运行时修复");
                }

                LogHelper.WriteLogToFile("AutoUpdate | 优先通过GitHub Releases API检测...");

                // 1. 优先通过GitHub Releases API获取
                var (apiVersion, apiDownloadUrl, apiReleaseNotes, apiReleaseTime) = await GetLatestGithubRelease(channel);
                if (!string.IsNullOrEmpty(apiVersion))
                {
                    int versionComparison = CompareReleaseVersions(apiVersion, localVersion);
                    bool repairCurrentVersion = runtimeRepairRequired && versionComparison == 0;
                    if (versionComparison > 0 || alwaysGetRemote || repairCurrentVersion)
                    {
                        LogHelper.WriteLogToFile(repairCurrentVersion
                            ? $"AutoUpdate | GitHub Releases API 找到同版本 net10 修复包: {apiVersion}"
                            : $"AutoUpdate | 通过GitHub Releases API发现新版本: {apiVersion}");

                        // 检查是否应该根据用户优先级推送更新（手动检查、版本修复和运行时修复不受灰度拦截）
                        if (!isVersionFix && !repairCurrentVersion && !isManualCheck)
                        {
                            DateTime releaseTime = apiReleaseTime ?? DateTime.Now;

                            // 尝试获取当前版本的发布时间
                            DateTime? currentVersionReleaseTime = await GetVersionReleaseTime(localVersion, channel);

                            bool shouldPush = DeviceIdentifier.ShouldPushUpdate(apiVersion, releaseTime, true, currentVersionReleaseTime, localVersion); // 明确标记为自动更新
                            if (!shouldPush)
                            {
                                var priority = DeviceIdentifier.GetUpdatePriority();
                                var daysBetweenVersions = currentVersionReleaseTime.HasValue
                                    ? (releaseTime - currentVersionReleaseTime.Value).TotalDays
                                    : (DateTime.Now - releaseTime).TotalDays;
                                LogHelper.WriteLogToFile($"AutoUpdate | 根据用户优先级({priority})，暂不推送更新 {apiVersion}，版本间隔: {daysBetweenVersions:F1} 天");
                                var group = (await GetAvailableLineGroupsOrdered(channel)).FirstOrDefault();
                                return (null, group, apiReleaseNotes); // 返回null表示不推送
                            }
                        }
                        else
                        {
                            LogHelper.WriteLogToFile(repairCurrentVersion
                                ? "AutoUpdate | 运行时修复模式，跳过分级策略检查"
                                : isManualCheck
                                    ? "AutoUpdate | 手动检查更新模式，跳过分级策略检查"
                                    : "AutoUpdate | 版本修复模式，跳过分级策略检查");
                        }

                        LogHelper.WriteLogToFile($"AutoUpdate | 准备安装更新 {apiVersion}");
                        UpdateLineGroup availableGroup = !string.IsNullOrWhiteSpace(apiDownloadUrl)
                            ? new UpdateLineGroup
                            {
                                GroupName = "GitHub Releases API",
                                VersionUrl = apiDownloadUrl,
                                DownloadUrlFormat = apiDownloadUrl,
                                IsDirectDownloadUrl = true,
                                SupportsIncrementalDownload = true
                            }
                            : (await GetAvailableLineGroupsOrdered(channel)).FirstOrDefault();
                        return (apiVersion, availableGroup, apiReleaseNotes);
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 当前版本已是最新 (GitHub Releases API)");
                        var availableGroup = (await GetAvailableLineGroupsOrdered(channel)).FirstOrDefault();
                        return (null, availableGroup, apiReleaseNotes);
                    }
                }

                // 2. GitHub 不可用时，再回退到智慧更新/国内镜像。
                if (!runtimeRepairRequired &&
                    channel == UpdateChannel.Release &&
                    MainWindow.Settings?.Startup?.IsSmartUpdate == true)
                {
                    try
                    {
                        var smart = await CheckSmartUpdate(channel, alwaysGetRemote, isVersionFix, isManualCheck);
                        if (smart.handled)
                        {
                            LogHelper.WriteLogToFile("AutoUpdate | GitHub 不可用，已回退到智慧更新 API");
                            return (smart.remoteVersion, smart.lineGroup, smart.releaseNotes);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 智慧更新 API 检查失败，继续回退线路组: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                // 3. 回退到原有 txt 线路组方案。
                LogHelper.WriteLogToFile("AutoUpdate | GitHub Releases API获取失败，回退到txt方案...");
                var availableGroups = await GetAvailableLineGroupsOrdered(channel);
                if (availableGroups.Count == 0)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 所有线路组均不可用", LogHelper.LogType.Error);
                    return (null, null, null);
                }
                foreach (var group in availableGroups)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 尝试使用线路组获取版本信息: {group.GroupName}");
                    string remoteVersion = await GetRemoteVersion(group.VersionUrl, channel);
                    if (remoteVersion != null)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 成功从线路组 {group.GroupName} 获取远程版本: {remoteVersion}");
                        if (!TryParseReleaseVersion(remoteVersion, out _, out _, out _))
                        {
                            LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 返回无效版本号: {remoteVersion}", LogHelper.LogType.Warning);
                            continue;
                        }
                        int versionComparison = CompareReleaseVersions(remoteVersion, localVersion);
                        bool repairCurrentVersion = runtimeRepairRequired && versionComparison == 0;
                        if (versionComparison > 0 || alwaysGetRemote || repairCurrentVersion)
                        {
                            LogHelper.WriteLogToFile(repairCurrentVersion
                                ? $"AutoUpdate | 线路组返回同版本 net10 修复包: {remoteVersion}"
                                : $"AutoUpdate | 发现新版本或强制获取: {remoteVersion}");

                            // 检查是否应该根据用户优先级推送更新（手动检查、版本修复和运行时修复不受灰度拦截）
                            if (!isVersionFix && !repairCurrentVersion && !isManualCheck)
                            {
                                // 尝试获取当前版本的发布时间
                                DateTime? currentVersionReleaseTime = await GetVersionReleaseTime(localVersion, channel);

                                bool shouldPush = DeviceIdentifier.ShouldPushUpdate(remoteVersion, DateTime.Now, true, currentVersionReleaseTime, localVersion); // 明确标记为自动更新
                                if (!shouldPush)
                                {
                                    var priority = DeviceIdentifier.GetUpdatePriority();
                                    LogHelper.WriteLogToFile($"AutoUpdate | 根据用户优先级({priority})，暂不推送更新 {remoteVersion}");
                                    return (null, group, null); // 返回null表示不推送
                                }
                            }
                            else
                            {
                                LogHelper.WriteLogToFile(repairCurrentVersion
                                    ? "AutoUpdate | 运行时修复模式，跳过分级策略检查"
                                    : isManualCheck
                                        ? "AutoUpdate | 手动检查更新模式，跳过分级策略检查"
                                        : "AutoUpdate | 版本修复模式，跳过分级策略检查");
                            }

                            LogHelper.WriteLogToFile($"AutoUpdate | 准备安装更新 {remoteVersion}");
                            return (remoteVersion, group, null);
                        }

                        LogHelper.WriteLogToFile("AutoUpdate | 当前版本已是最新");
                        return (null, group, null);
                    }

                    LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 获取版本失败，尝试下一个线路组", LogHelper.LogType.Warning);
                }
                LogHelper.WriteLogToFile("AutoUpdate | 所有线路组均无法获取版本信息", LogHelper.LogType.Error);
                return (null, null, null);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | CheckForUpdates错误: {ex.Message}", LogHelper.LogType.Error);
                return (null, null, null);
            }
        }

        // 使用指定线路组下载新版
        public static async Task<bool> DownloadSetupFile(string version, UpdateLineGroup group)
        {
            return await DownloadSetupFileWithFallback(version, new List<UpdateLineGroup> { group });
        }

        internal static string BuildManifestUrlFromPackageUrl(string packageUrl)
        {
            if (string.IsNullOrWhiteSpace(packageUrl)) return null;
            int queryIndex = packageUrl.IndexOf('?');
            string pathPart = queryIndex >= 0 ? packageUrl.Substring(0, queryIndex) : packageUrl;
            const string zipExtension = ".zip";
            if (!pathPart.EndsWith(zipExtension, StringComparison.OrdinalIgnoreCase)) return null;
            return pathPart.Substring(0, pathPart.Length - zipExtension.Length) + ".manifest.json";
        }

        internal static string BuildUnifiedManifestUrlFromPackageUrl(string packageUrl, string version)
        {
            if (string.IsNullOrWhiteSpace(packageUrl) || string.IsNullOrWhiteSpace(version)) return null;
            int queryIndex = packageUrl.IndexOf('?');
            string pathPart = queryIndex >= 0 ? packageUrl.Substring(0, queryIndex) : packageUrl;
            if (!pathPart.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) return null;
            int slashIndex = pathPart.LastIndexOf('/');
            if (slashIndex < 0) return null;
            string normalizedVersion = NormalizeVersionForUpdate(version);
            return pathPart.Substring(0, slashIndex + 1) +
                   $"InkCanvasForClass.CE.{normalizedVersion}.manifest.json";
        }

        private static string FormatVersionUrl(string template, string version)
        {
            if (string.IsNullOrWhiteSpace(template)) return null;
            return template.Contains("{0}") ? string.Format(template, version) : template;
        }

        internal static string BuildUnifiedManifestUrlFromGroup(UpdateLineGroup group, string version)
        {
            if (group == null || string.IsNullOrWhiteSpace(group.DownloadUrlFormat) ||
                string.IsNullOrWhiteSpace(version))
            {
                return null;
            }

            string formatted = FormatVersionUrl(group.DownloadUrlFormat, version);
            int queryIndex = formatted.IndexOf('?');
            string pathPart = queryIndex >= 0 ? formatted.Substring(0, queryIndex) : formatted;
            if (pathPart.IndexOf("/releases/download/", StringComparison.OrdinalIgnoreCase) < 0)
                return null;
            int slashIndex = pathPart.LastIndexOf('/');
            if (slashIndex < 0) return null;
            return pathPart.Substring(0, slashIndex + 1) +
                   $"InkCanvasForClass.CE.{NormalizeVersionForUpdate(version)}.manifest.json";
        }

        internal static string BuildPackageUrlForGroup(
            UpdateLineGroup group,
            string version,
            string mappedPackageName)
        {
            if (group == null || string.IsNullOrWhiteSpace(group.DownloadUrlFormat)) return null;
            string formatted = FormatVersionUrl(group.DownloadUrlFormat, version);
            if (string.IsNullOrWhiteSpace(formatted)) return null;

            int queryIndex = formatted.IndexOf('?');
            string pathPart = queryIndex >= 0 ? formatted.Substring(0, queryIndex) : formatted;
            string queryString = queryIndex >= 0 ? formatted.Substring(queryIndex) : string.Empty;
            bool canReplaceFileName = !group.IsDirectDownloadUrl ||
                                      pathPart.IndexOf("/releases/download/", StringComparison.OrdinalIgnoreCase) >= 0;
            if (canReplaceFileName && IsSafeUpdatePackageFileName(mappedPackageName) &&
                pathPart.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                int slashIndex = pathPart.LastIndexOf('/');
                if (slashIndex >= 0)
                    return pathPart.Substring(0, slashIndex + 1) + mappedPackageName + queryString;
            }

            return group.IsDirectDownloadUrl
                ? formatted
                : AppendUpdatePackageSuffixBeforeZipExtension(formatted);
        }

        private static async Task<VersionedUpdateManifest> ResolveUpdatePackageMappingAsync(
            string version,
            IEnumerable<UpdateLineGroup> groups,
            CancellationToken cancellationToken)
        {
            if (groups == null) return null;
            var tried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (UpdateLineGroup group in groups)
            {
                cancellationToken.ThrowIfCancellationRequested();
                string manifestUrl = BuildUnifiedManifestUrlFromGroup(group, version);
                if (string.IsNullOrWhiteSpace(manifestUrl) || !tried.Add(manifestUrl))
                    continue;

                try
                {
                    VersionedUpdateManifest package =
                        await VersionedUpdateManager.TryFetchReleasePackageAsync(
                            version,
                            manifestUrl,
                            cancellationToken).ConfigureAwait(false);
                    if (package != null && IsSafeUpdatePackageFileName(package.PackageName))
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 已从统一映射表解析更新包: {package.PackageName}（{manifestUrl}）");
                        return package;
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 读取统一映射表失败（{group.GroupName}）: {ex.Message}",
                        LogHelper.LogType.Warning);
                }
            }

            return null;
        }

        internal static List<UpdateDownloadCandidate> BuildIncrementalDownloadCandidates(
            string version,
            IEnumerable<UpdateLineGroup> groups,
            VersionedUpdateManifest mappedPackage = null)
        {
            var candidates = new List<UpdateDownloadCandidate>();
            if (groups == null) return candidates;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var group in groups)
            {
                if (group == null || string.IsNullOrWhiteSpace(group.DownloadUrlFormat)) continue;
                if (!group.SupportsIncrementalDownload) continue;
                string packageUrl = BuildPackageUrlForGroup(
                    group,
                    version,
                    mappedPackage?.PackageName);
                if (string.IsNullOrWhiteSpace(packageUrl)) continue;

                string legacyManifestUrl = BuildManifestUrlFromPackageUrl(packageUrl);
                string manifestUrl = BuildUnifiedManifestUrlFromGroup(group, version) ??
                                     BuildUnifiedManifestUrlFromPackageUrl(packageUrl, version) ??
                                     legacyManifestUrl;
                AddCandidate(
                    candidates,
                    seen,
                    group.GroupName ?? "未知线路",
                    packageUrl,
                    manifestUrl);

                // Smart Update and GitHub API often return only the ZIP URL. Pair that exact
                // package URL with the official release manifest (and common proxies) so range
                // download can still use the primary CDN selected by smart update.
                if (!group.IsDirectDownloadUrl && !string.IsNullOrWhiteSpace(manifestUrl))
                    continue;

                string packageName = IsSafeUpdatePackageFileName(mappedPackage?.PackageName)
                    ? mappedPackage.PackageName
                    : Path.GetFileName(GetUpdateZipFileName(version));
                string legacyManifestName = packageName.Replace(".zip", ".manifest.json");
                string unifiedManifestName =
                    $"InkCanvasForClass.CE.{NormalizeVersionForUpdate(version)}.manifest.json";
                string releaseRepository = GetGithubReleaseRepository(GetUpdateChannelForManifest());
                string releasePath = $"https://github.com/{releaseRepository}/releases/download/{version}/{unifiedManifestName}";
                string legacyReleasePath = $"https://github.com/{releaseRepository}/releases/download/{version}/{legacyManifestName}";
                string releasePackagePath = $"https://github.com/{releaseRepository}/releases/download/{version}/{packageName}";
                string[] manifestFallbacks =
                {
                    releasePath,
                    "https://edgeone.gh-proxy.org/" + releasePath,
                    "https://hk.gh-proxy.org/" + releasePath,
                    "https://gh-proxy.org/" + releasePath,
                    legacyReleasePath
                };
                foreach (string fallbackManifest in manifestFallbacks)
                {
                    if (string.Equals(fallbackManifest, manifestUrl, StringComparison.OrdinalIgnoreCase))
                        continue;
                    AddCandidate(
                        candidates,
                        seen,
                        (group.GroupName ?? "未知线路") + " (Release manifest)",
                        packageUrl,
                        fallbackManifest);
                }

                string[] packageFallbacks =
                {
                    releasePackagePath,
                    "https://edgeone.gh-proxy.org/" + releasePackagePath,
                    "https://hk.gh-proxy.org/" + releasePackagePath,
                    "https://gh-proxy.org/" + releasePackagePath
                };
                foreach (string fallbackPackage in packageFallbacks)
                {
                    string prefix = fallbackPackage.Substring(0, fallbackPackage.LastIndexOf('/') + 1);
                    AddCandidate(
                        candidates,
                        seen,
                        (group.GroupName ?? "未知线路") + " (Release package)",
                        fallbackPackage,
                        prefix + unifiedManifestName);
                }
            }

            return candidates;
        }

        private static UpdateChannel GetUpdateChannelForManifest()
        {
            try
            {
                return MainWindow.Settings?.Startup?.UpdateChannel ?? UpdateChannel.Release;
            }
            catch
            {
                return UpdateChannel.Release;
            }
        }

        private static void AddCandidate(
            List<UpdateDownloadCandidate> candidates,
            HashSet<string> seen,
            string groupName,
            string packageUrl,
            string manifestUrl)
        {
            if (string.IsNullOrWhiteSpace(manifestUrl)) return;
            string key = packageUrl + "\n" + manifestUrl;
            if (!seen.Add(key)) return;
            candidates.Add(new UpdateDownloadCandidate
            {
                GroupName = groupName,
                PackageUrl = packageUrl,
                ManifestUrl = manifestUrl
            });
        }

        // 使用多线路组下载新版（支持自动切换）
        public static async Task<bool> DownloadSetupFileWithFallback(string version, List<UpdateLineGroup> groups, Action<double, string> progressCallback = null)
        {
            SetDownloadFailure(DownloadFailureReason.None);
            var session = BeginDownloadSession();
            try
            {
                version = NormalizeVersionForUpdate(version);
                statusFilePath = GetUpdateDownloadStatusFilePath(version);

                if (VersionedUpdateManager.IsPreparedInstall(version))
                {
                    SaveDownloadStatus(true);
                    SetDownloadFailure(DownloadFailureReason.None);
                    LogHelper.WriteLogToFile($"AutoUpdate | 版本 {version} 的增量更新已准备完成");
                    progressCallback?.Invoke(100, "增量更新已准备完成");
                    return true;
                }

                // 状态文件说"已下载"但 zip 不存在（用户/杀软清理过 Updates 目录），
                // 不能短路返回成功——必须重新下载，否则 InstallNewVersionApp 找不到文件。
                if (File.Exists(statusFilePath) && File.ReadAllText(statusFilePath).Trim().ToLower() == "true")
                {
                    var zipPath = GetLocalUpdateZipFilePath(version);
                    if (File.Exists(zipPath))
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 安装包已下载");
                        progressCallback?.Invoke(100, "已下载完成");
                        return true;
                    }
                    // zip 不存在则回退下载，并清理状态文件以避免下次再误判。
                    try { File.Delete(statusFilePath); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Update] 删除失效的下载状态文件 {statusFilePath} 失败，下次检查可能仍误判为已下载: {ex.Message}", LogHelper.LogType.Info);
                    }
                    LogHelper.WriteLogToFile("AutoUpdate | 状态文件存在但 zip 缺失，重新下载", LogHelper.LogType.Warning);
                }

                DeletePersistedPackageName(version);
                VersionedUpdateManifest mappedPackage = null;
                try
                {
                    mappedPackage = await ResolveUpdatePackageMappingAsync(version, groups, session.Token);
                    if (mappedPackage != null)
                    {
                        SavePersistedPackageName(version, mappedPackage.PackageName);
                        VersionedUpdateManager.RememberExpectedPackageHash(version, mappedPackage.PackageSha256);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 解析统一映射表时出错，将回退旧命名规则: {ex.Message}",
                        LogHelper.LogType.Warning);
                }

                if (GetUpdateBranch() == "net10")
                {
                    var incrementalCandidates = BuildIncrementalDownloadCandidates(version, groups, mappedPackage);
                    if (incrementalCandidates.Count > 0 &&
                        await VersionedUpdateManager.TryDownloadIncrementalUpdateAsync(
                            version,
                            incrementalCandidates,
                            progressCallback,
                            session.Token))
                    {
                        SaveDownloadStatus(true);
                        SetDownloadFailure(DownloadFailureReason.None);
                        LogHelper.WriteLogToFile($"AutoUpdate | 版本 {version} 已通过哈希差分增量下载");
                        return true;
                    }
                    LogHelper.WriteLogToFile(
                        "AutoUpdate | 增量清单不可用或下载失败，回退到完整 ZIP 下载",
                        LogHelper.LogType.Warning);
                }

                // 确保更新目录存在
                if (!Directory.Exists(UpdateCachePath))
                {
                    Directory.CreateDirectory(UpdateCachePath);
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建更新目录: {UpdateCachePath}");
                }

                string zipFilePath = GetLocalUpdateZipFilePath(version);
                LogHelper.WriteLogToFile($"AutoUpdate | 目标文件路径: {zipFilePath}");

                SaveDownloadStatus(false);

                // 依次尝试每个线路组
                CancellationToken groupLoopToken = session.Token;
                foreach (var group in groups)
                {
                    if (groupLoopToken.IsCancellationRequested)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 用户已取消，停止尝试后续线路组");
                        break;
                    }

                    string url = BuildPackageUrlForGroup(group, version, mappedPackage?.PackageName);
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 缺少下载地址，跳过", LogHelper.LogType.Warning);
                        continue;
                    }
                    LogHelper.WriteLogToFile($"AutoUpdate | 尝试从线路组 {group.GroupName} 下载: {url}");

                    bool downloadSuccess = await DownloadFile(url, zipFilePath, progressCallback, session.Token);

                    if (groupLoopToken.IsCancellationRequested)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 用户已取消，停止尝试后续线路组");
                        break;
                    }

                    if (downloadSuccess)
                    {
                        if (VersionedUpdateManager.TryGetExpectedPackageSha256(version, out string expectedHash) &&
                            !VersionedUpdatePlan.FileMatchesSha256(zipFilePath, expectedHash))
                        {
                            LogHelper.WriteLogToFile(
                                $"AutoUpdate | 完整安装包 SHA-256 与更新清单不一致: {zipFilePath}",
                                LogHelper.LogType.Error);
                            try { File.Delete(zipFilePath); } catch { }
                            SetDownloadFailure(DownloadFailureReason.IntegrityCheckFailed);
                            continue;
                        }

                        SaveDownloadStatus(true);
                        SetDownloadFailure(DownloadFailureReason.None);
                        LogHelper.WriteLogToFile($"AutoUpdate | 从线路组 {group.GroupName} 下载成功");
                        progressCallback?.Invoke(100, "下载完成");
                        return true;
                    }

                    LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 下载失败，尝试下一个线路组", LogHelper.LogType.Warning);
                }

                LogHelper.WriteLogToFile("AutoUpdate | 所有线路组下载均失败", LogHelper.LogType.Error);
                progressCallback?.Invoke(0, "所有线路组下载均失败");
                if (LastDownloadFailure == DownloadFailureReason.None)
                    SetDownloadFailure(DownloadFailureReason.NetworkOrAllLinesFailed);
                return false;
            }
            catch (OperationCanceledException)
            {
                LogHelper.WriteLogToFile("AutoUpdate | 下载已被用户取消", LogHelper.LogType.Warning);
                SaveDownloadStatus(false);
                progressCallback?.Invoke(0, "下载已取消");
                SetDownloadFailure(DownloadFailureReason.Cancelled);
                return false;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 下载更新时出错: {ex.Message}", LogHelper.LogType.Error);
                if (ex.InnerException != null)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 内部异常: {ex.InnerException.Message}", LogHelper.LogType.Error);
                }

                SaveDownloadStatus(false);
                progressCallback?.Invoke(0, $"下载异常: {ex.Message}");
                if (LastDownloadFailure == DownloadFailureReason.None)
                    SetDownloadFailure(DownloadFailureReason.NetworkOrAllLinesFailed);
                return false;
            }
            finally
            {
                EndDownloadSession(session);
            }
        }

        // 下载文件的具体实现
        public static async Task<bool> DownloadFile(string fileUrl, string destinationPath, Action<double, string> progressCallback = null, CancellationToken externalToken = default)
        {
            LogHelper.WriteLogToFile($"AutoUpdate | 正在尝试多线程下载: {fileUrl}");
            int maxRetry = 3;
            // 降低并发数，减少网络压力
            int[] threadOptions = { 32, 16, 8, 4, 1 };

            if (externalToken == default)
            {
                lock (_activeDownloadLock)
                {
                    // 兼容无显式令牌的调用：取任一进行中的会话令牌；无会话则不可取消
                    externalToken = _activeDownloadSessions.FirstOrDefault()?.Token ?? CancellationToken.None;
                }
            }

            // 检查服务器是否支持Range分块下载
            bool supportRange = false;
            long totalSize = -1;
            try
            {
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                    client.Timeout = RequestTimeout;
                    var req = new HttpRequestMessage(HttpMethod.Head, fileUrl);
                    req.Headers.Range = new RangeHeaderValue(0, 0);
                    var resp = await client.SendAsync(req);
                    if (resp.StatusCode == HttpStatusCode.PartialContent)
                    {
                        supportRange = true;
                        if (resp.Content.Headers.ContentRange != null && resp.Content.Headers.ContentRange.Length.HasValue)
                        {
                            totalSize = resp.Content.Headers.ContentRange.Length.Value;
                        }
                        else if (resp.Content.Headers.ContentLength.HasValue)
                        {
                            totalSize = resp.Content.Headers.ContentLength.Value;
                        }
                    }
                    else if (resp.StatusCode == HttpStatusCode.OK)
                    {
                        supportRange = false;
                        if (resp.Content.Headers.ContentLength.HasValue)
                        {
                            totalSize = resp.Content.Headers.ContentLength.Value;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 检查Range支持时异常: {ex.Message}", LogHelper.LogType.Warning);
            }

            if (!supportRange)
            {
                LogHelper.WriteLogToFile("AutoUpdate | 服务器不支持分块下载，自动降级为单线程下载");
                progressCallback?.Invoke(0, "服务器不支持分块下载，自动降级为单线程下载");
                return await DownloadSingleThread(fileUrl, destinationPath, totalSize, progressCallback, externalToken);
            }

            foreach (int threadCount in threadOptions)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 尝试使用 {threadCount} 线程下载");
                progressCallback?.Invoke(0, $"尝试使用 {threadCount} 线程下载");

                if (totalSize <= 0)
                {
                    totalSize = await GetContentLength(fileUrl);
                }
                if (totalSize <= 0)
                {
                    progressCallback?.Invoke(0, "无法获取文件大小，取消下载");
                    SetDownloadFailure(DownloadFailureReason.NetworkOrAllLinesFailed);
                    return false;
                }

                // 根据文件大小动态调整分块大小，避免分块过小
                int minBlockSize = 32 * 1024; // 最小32KB
                int blockSize = Math.Max(minBlockSize, (int)Math.Ceiling((double)totalSize / threadCount));
                int blockCount = (int)Math.Ceiling((double)totalSize / blockSize);

                LogHelper.WriteLogToFile($"AutoUpdate | 文件大小: {totalSize}, 分块数: {blockCount}, 分块大小: {blockSize}");

                var blockQueue = new ConcurrentQueue<BlockTask>();
                var finishedBlocks = new ConcurrentDictionary<int, bool>();
                long[] blockDownloaded = new long[blockCount];

                for (int i = 0; i < blockCount; i++)
                {
                    long start = i * blockSize;
                    long end = Math.Min(start + blockSize - 1, totalSize - 1);
                    blockQueue.Enqueue(new BlockTask { Index = i, Start = start, End = end, RetryCount = 0 });
                }

                CancellationTokenSource cts = new CancellationTokenSource();
                var tasks = new List<Task>();

                for (int t = 0; t < threadCount; t++)
                {
                    tasks.Add(Task.Run(async () =>
                    {
                        while (blockQueue.TryDequeue(out var block))
                        {
                            bool success = false;
                            string tempPath = destinationPath + $".part{block.Index}";

                            for (int retry = block.RetryCount; retry < maxRetry && !success; retry++)
                            {
                                try
                                {
                                    using (var client = new HttpClient())
                                    {
                                        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                                        var req = new HttpRequestMessage(HttpMethod.Get, fileUrl);
                                        req.Headers.Range = new RangeHeaderValue(block.Start, block.End);

                                        // 增加连接超时设置
                                        client.Timeout = TimeSpan.FromSeconds(30);

                                        var downloadCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, externalToken);
                                        var lastReadTime = DateTime.UtcNow;
                                        bool dataReceived = false;

                                        using (var resp = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, downloadCts.Token))
                                        {
                                            LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index} 响应状态: {resp.StatusCode}");
                                            resp.EnsureSuccessStatusCode();
                                            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
                                            {
                                                var stream = await resp.Content.ReadAsStreamAsync();
                                                byte[] buffer = new byte[8192];
                                                int read;
                                                long blockDownloadedBytes = 0;

                                                while (true)
                                                {
                                                    var readTask = stream.ReadAsync(buffer, 0, buffer.Length, downloadCts.Token);
                                                    var timeoutTask = Task.Delay(20000, downloadCts.Token); // 增加到20秒超时
                                                    var completed = await Task.WhenAny(readTask, timeoutTask);
                                                    if (completed == timeoutTask)
                                                    {
                                                        LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index} 20秒无数据，线程超时重试", LogHelper.LogType.Warning);
                                                        progressCallback?.Invoke(0, $"分块{block.Index} 20秒无数据，线程超时重试");
                                                        downloadCts.Cancel();
                                                        break;
                                                    }
                                                    read = await readTask;
                                                    if (read <= 0) break;
                                                    await fs.WriteAsync(buffer, 0, read, downloadCts.Token);
                                                    blockDownloadedBytes += read;
                                                    blockDownloaded[block.Index] = blockDownloadedBytes;
                                                    lastReadTime = DateTime.UtcNow;
                                                    dataReceived = true;

                                                    // 合并所有块进度
                                                    long totalDownloaded = blockDownloaded.Sum();
                                                    double percent = (double)totalDownloaded / totalSize * 100;
                                                    progressCallback?.Invoke(percent, $"多线程下载中({threadCount}线程): {percent:F1}%");
                                                }
                                            }
                                        }

                                        if (!dataReceived)
                                        {
                                            throw new IOException("分块下载超时无数据");
                                        }

                                        // 验证分块大小是否正确
                                        var fileInfo = new FileInfo(tempPath);
                                        long expectedSize = block.End - block.Start + 1;
                                        if (fileInfo.Length != expectedSize)
                                        {
                                            LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index}大小不匹配，期望:{expectedSize}，实际:{fileInfo.Length}", LogHelper.LogType.Warning);
                                            throw new IOException($"分块{block.Index}大小不匹配");
                                        }
                                    }
                                    success = true;
                                    LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index}下载成功");
                                }
                                catch (Exception ex) when (ex is HttpRequestException || ex is IOException || ex is TaskCanceledException || ex is OperationCanceledException)
                                {
                                    // 用户主动取消：不再重试
                                    if (externalToken.IsCancellationRequested)
                                    {
                                        LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index}下载已被用户取消", LogHelper.LogType.Warning);
                                        if (File.Exists(tempPath))
                                        {
                                            try { File.Delete(tempPath); }
                                            catch (Exception deleteEx)
                                            {
                                                LogHelper.WriteLogToFile($"[Update] 取消分块{block.Index}下载后删除临时分块文件 {tempPath} 失败: {deleteEx.Message}", LogHelper.LogType.Info);
                                            }
                                        }
                                        cts.Cancel();
                                        return;
                                    }

                                    LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index}下载失败，第{retry + 1}次: {ex.Message}", LogHelper.LogType.Warning);
                                    progressCallback?.Invoke(0, $"分块{block.Index}下载失败，第{retry + 1}次: {ex.Message}");

                                    // 清理可能损坏的分块文件
                                    if (File.Exists(tempPath))
                                    {
                                        try { File.Delete(tempPath); } catch (Exception innerEx) { System.Diagnostics.Debug.WriteLine(innerEx); }
                                    }

                                    // 增加重试间隔，避免频繁重试
                                    try { await Task.Delay(2000 * (retry + 1), externalToken); }
                                    catch (OperationCanceledException) { cts.Cancel(); return; }
                                }
                            }
                            if (success)
                            {
                                finishedBlocks[block.Index] = true;
                            }
                            else if (block.RetryCount + 1 < maxRetry)
                            {
                                // 失败但未超最大重试，重新入队
                                block.RetryCount++;
                                blockQueue.Enqueue(block);
                            }
                            else
                            {
                                // 超过最大重试，取消所有任务
                                LogHelper.WriteLogToFile($"AutoUpdate | 分块{block.Index}超过最大重试次数，取消下载", LogHelper.LogType.Error);
                                cts.Cancel();
                                break;
                            }
                        }
                    }));
                }

                await Task.WhenAll(tasks);

                if (cts.IsCancellationRequested || finishedBlocks.Count != blockCount)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | {threadCount}线程下载失败，完成分块数: {finishedBlocks.Count}/{blockCount}", LogHelper.LogType.Warning);
                    progressCallback?.Invoke(0, $"{threadCount}线程下载失败，完成分块数: {finishedBlocks.Count}/{blockCount}");

                    // 清理分块文件
                    for (int i = 0; i < blockCount; i++)
                    {
                        string tempPath = destinationPath + $".part{i}";
                        if (File.Exists(tempPath)) File.Delete(tempPath);
                    }

                    if (threadCount == threadOptions.Last())
                    {
                        // 已经是最后一次尝试，降级为单线程
                        LogHelper.WriteLogToFile("AutoUpdate | 所有多线程尝试失败，降级为单线程下载");
                        progressCallback?.Invoke(0, "所有多线程尝试失败，降级为单线程下载");
                        return await DownloadSingleThread(fileUrl, destinationPath, totalSize, progressCallback, externalToken);
                    }

                    LogHelper.WriteLogToFile($"AutoUpdate | {threadCount}线程下载失败，尝试降级为{threadOptions[Array.IndexOf(threadOptions, threadCount) + 1]}线程");
                    progressCallback?.Invoke(0, $"{threadCount}线程下载失败，尝试降级为{threadOptions[Array.IndexOf(threadOptions, threadCount) + 1]}线程");
                    continue;
                }

                // 合并所有块（带文件锁重试，避免杀软扫描或残留句柄导致占用失败）
                Exception mergeError = null;
                for (int mergeAttempt = 0; mergeAttempt < 3; mergeAttempt++)
                {
                    try
                    {
                        // 合并前清理可能残留的目标文件（上一轮失败可能留下被占用的半成品）
                        if (mergeAttempt > 0)
                        {
                            try { await Task.Delay(1000, externalToken); }
                            catch (OperationCanceledException) { return false; }
                            TryDeleteFileWithRetry(destinationPath);
                        }

                        using (var output = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            for (int i = 0; i < blockCount; i++)
                            {
                                string tempPath = destinationPath + $".part{i}";
                                if (!File.Exists(tempPath))
                                {
                                    throw new FileNotFoundException($"分块文件不存在: {tempPath}");
                                }

                                using (var input = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                                {
                                    await input.CopyToAsync(output);
                                }
                                TryDeleteFileWithRetry(tempPath);
                            }
                        }

                        progressCallback?.Invoke(100, $"多线程下载完成({threadCount}线程)");
                        LogHelper.WriteLogToFile($"AutoUpdate | 多线程下载完成({threadCount}线程)");

                        // 文件大小校验
                        FileInfo fileInfo = new FileInfo(destinationPath);
                        if (fileInfo.Length != totalSize)
                        {
                            LogHelper.WriteLogToFile($"AutoUpdate | 文件大小校验失败，本地：{fileInfo.Length}，服务器：{totalSize}", LogHelper.LogType.Error);
                            TryDeleteFileWithRetry(destinationPath);
                            progressCallback?.Invoke(0, UpdateStrings.Msg_UpdateIntegrityFailed);
                            SetDownloadFailure(DownloadFailureReason.IntegrityCheckFailed);
                            return false;
                        }

                        // ZIP文件完整性校验
                        if (destinationPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                        {
                            try
                            {
                                ZipFile.OpenRead(destinationPath).Dispose();
                            }
                            catch (Exception zipEx)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | ZIP文件解压测试失败，文件可能已损坏: {zipEx.Message}", LogHelper.LogType.Error);
                                TryDeleteFileWithRetry(destinationPath);
                                progressCallback?.Invoke(0, UpdateStrings.Msg_UpdateIntegrityFailed);
                                SetDownloadFailure(DownloadFailureReason.IntegrityCheckFailed);
                                return false;
                            }
                        }
                        return true;
                    }
                    catch (Exception ex)
                    {
                        mergeError = ex;
                        LogHelper.WriteLogToFile($"AutoUpdate | 合并分块文件时出错(第{mergeAttempt + 1}次): {ex.Message}", LogHelper.LogType.Warning);
                        TryDeleteFileWithRetry(destinationPath);
                        if (externalToken.IsCancellationRequested)
                        {
                            progressCallback?.Invoke(0, "下载已取消");
                            SetDownloadFailure(DownloadFailureReason.Cancelled);
                            return false;
                        }
                        // 仅对文件占用类异常重试；其它异常重试一次后放弃
                        bool isFileLock = ex is IOException && ex.Message != null &&
                            (ex.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
                             ex.Message.Contains("正由另一进程使用", StringComparison.OrdinalIgnoreCase));
                        if (!isFileLock) break;
                    }
                }
                LogHelper.WriteLogToFile($"AutoUpdate | 合并分块文件最终失败: {mergeError?.Message}", LogHelper.LogType.Error);
                bool finalFileLock = mergeError is IOException && mergeError.Message != null &&
                    (mergeError.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
                     mergeError.Message.Contains("正由另一进程使用", StringComparison.OrdinalIgnoreCase));
                progressCallback?.Invoke(0, finalFileLock
                        ? UpdateStrings.Msg_UpdateFileInUse
                        : string.Format(UpdateStrings.Msg_UpdateMergeFailed, mergeError?.Message ?? ""));
                SetDownloadFailure(finalFileLock ? DownloadFailureReason.FileInUse : DownloadFailureReason.MergeFailed);
                return false;
            }
            return false;
        }

        /// <summary>
        /// 删除文件并对文件占用异常做有限重试，避免杀软扫描或残留句柄导致删除失败。
        /// </summary>
        private static void TryDeleteFileWithRetry(string path, int maxRetry = 3)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            for (int i = 0; i < maxRetry; i++)
            {
                try { File.Delete(path); return; }
                catch (IOException)
                {
                    try { Thread.Sleep(500); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[Update] 删除文件 {path} 占用重试时的等待被打断，放弃继续重试: {ex.Message}", LogHelper.LogType.Info);
                    }
                }
                catch { return; }
            }
        }

        // 单线程下载方法
        private static async Task<bool> DownloadSingleThread(string fileUrl, string destinationPath, long totalSize, Action<double, string> progressCallback = null, CancellationToken externalToken = default)
        {
            try
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 开始单线程下载: {fileUrl}");
                progressCallback?.Invoke(0, "开始单线程下载");

                CancellationToken token = externalToken;
                if (token == default)
                {
                    lock (_activeDownloadLock)
                    {
                        token = _activeDownloadSessions.FirstOrDefault()?.Token ?? CancellationToken.None;
                    }
                }

                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
                    client.Timeout = TimeSpan.FromMinutes(10); // 单线程下载设置更长的超时时间

                    long expectedLength = totalSize > 0 ? totalSize : -1;
                    using (var resp = await client.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, token))
                    {
                        resp.EnsureSuccessStatusCode();
                        if (resp.Content.Headers.ContentLength.HasValue && resp.Content.Headers.ContentLength.Value > 0)
                            expectedLength = resp.Content.Headers.ContentLength.Value;

                        using (var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            var stream = await resp.Content.ReadAsStreamAsync();
                            byte[] buffer = new byte[8192];
                            int read;
                            long downloaded = 0;
                            var lastProgressUpdate = DateTime.UtcNow;

                            while ((read = await stream.ReadAsync(buffer, 0, buffer.Length, token)) > 0)
                            {
                                await fs.WriteAsync(buffer, 0, read, token);
                                downloaded += read;

                                // 限制进度更新频率，避免UI卡顿
                                if (DateTime.UtcNow - lastProgressUpdate > TimeSpan.FromMilliseconds(500))
                                {
                                    if (expectedLength > 0)
                                    {
                                        double percent = (double)downloaded / expectedLength * 100;
                                        progressCallback?.Invoke(percent, $"单线程下载中: {percent:F1}%");
                                    }
                                    lastProgressUpdate = DateTime.UtcNow;
                                }
                            }
                        }
                    }

                    // 校验文件大小与 ZIP 完整性（防止代理返回截断流或 HTML 错误页被当作合法更新包）
                    var fileInfo = new FileInfo(destinationPath);
                    if (!fileInfo.Exists || fileInfo.Length <= 0 ||
                        (expectedLength > 0 && fileInfo.Length != expectedLength))
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 单线程下载文件大小校验失败，本地：{fileInfo.Length}，服务器：{expectedLength}",
                            LogHelper.LogType.Error);
                        TryDeleteFileWithRetry(destinationPath);
                        progressCallback?.Invoke(0, UpdateStrings.Msg_UpdateIntegrityFailed);
                        SetDownloadFailure(DownloadFailureReason.IntegrityCheckFailed);
                        return false;
                    }

                    if (destinationPath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                    {
                        try
                        {
                            using (ZipFile.OpenRead(destinationPath)) { }
                        }
                        catch (Exception zipEx)
                        {
                            LogHelper.WriteLogToFile(
                                $"AutoUpdate | 单线程下载 ZIP 完整性校验失败: {zipEx.Message}",
                                LogHelper.LogType.Error);
                            TryDeleteFileWithRetry(destinationPath);
                            progressCallback?.Invoke(0, UpdateStrings.Msg_UpdateIntegrityFailed);
                            SetDownloadFailure(DownloadFailureReason.IntegrityCheckFailed);
                            return false;
                        }
                    }
                }

                progressCallback?.Invoke(100, "单线程下载完成");
                LogHelper.WriteLogToFile("AutoUpdate | 单线程下载完成");
                return true;
            }
            catch (OperationCanceledException)
            {
                LogHelper.WriteLogToFile("AutoUpdate | 单线程下载已被取消", LogHelper.LogType.Warning);
                progressCallback?.Invoke(0, "下载已取消");
                try { if (File.Exists(destinationPath)) File.Delete(destinationPath); }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"[Update] 取消单线程下载后删除半成品文件 {destinationPath} 失败（下次更新会重新下载）: {ex.Message}", LogHelper.LogType.Info);
                }
                SetDownloadFailure(DownloadFailureReason.Cancelled);
                return false;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 单线程下载失败: {ex.Message}", LogHelper.LogType.Error);
                bool isFileLock = ex is IOException && ex.Message != null &&
                    (ex.Message.Contains("being used by another process", StringComparison.OrdinalIgnoreCase) ||
                     ex.Message.Contains("正由另一进程使用", StringComparison.OrdinalIgnoreCase));
                progressCallback?.Invoke(0, isFileLock
                    ? UpdateStrings.Msg_UpdateFileInUse
                    : $"单线程下载失败: {ex.Message}");
                SetDownloadFailure(isFileLock ? DownloadFailureReason.FileInUse : DownloadFailureReason.NetworkOrAllLinesFailed);
                return false;
            }
        }

        // 获取文件总大小
        private static async Task<long> GetContentLength(string fileUrl)
        {
            try
            {
                using (var client = new HttpClient())
                {
                    client.Timeout = RequestTimeout;
                    var req = new HttpRequestMessage(HttpMethod.Head, fileUrl);
                    var resp = await client.SendAsync(req);
                    if (resp.IsSuccessStatusCode && resp.Content.Headers.ContentLength.HasValue)
                        return resp.Content.Headers.ContentLength.Value;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
            return -1;
        }

        /// <summary>
        /// 将下载完成状态写入预定义的状态文件以供后续检查。
        /// </summary>
        /// <param name="isSuccess">指示下载是否成功；将以字符串形式写入状态文件（"True" 或 "False"）。</param>
        /// <remarks>
        /// 如果状态文件路径为空则不执行任何操作；方法内部捕获异常并记录日志，不会向调用方抛出异常。
        /// </remarks>
        private static void SaveDownloadStatus(bool isSuccess)
        {
            try
            {
                if (statusFilePath == null) return;

                string directory = Path.GetDirectoryName(statusFilePath);
                if (!Directory.Exists(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                File.WriteAllText(statusFilePath, isSuccess.ToString());
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 保存下载状态时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 交接前释放当前实例的 GPU 资源。弱驱动在双进程并发使用图形栈时会触发 VIDEO_* 蓝屏，
        /// 因此必须先释放再拉起新进程；释放失败只记日志，不阻断交接。
        /// </summary>
        private static void ReleaseGpuBeforeHandoff(string stage)
        {
            try
            {
                if (Application.Current?.MainWindow is MainWindow mainWindow)
                    mainWindow.Dispatcher.Invoke(new Action(mainWindow.ReleaseGpuResourcesForHandoff));
                LogHelper.WriteLogToFile($"AutoUpdate | {stage}：已在交接前释放 GPU 资源", LogHelper.LogType.Info);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"AutoUpdate | {stage}：交接前释放 GPU 资源失败（继续交接）: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }

        /// <summary>
        /// 安装指定版本的更新包并启动新版本进程以完成替换，然后退出当前应用程序。
        /// </summary>
        /// <remarks>
        /// 该方法会临时将 App.IsUpdateInstalling 置为 true、尝试关闭进程保护（并在结束时还原）、在必要时备份当前设置、解压更新 ZIP、启动解压后的新可执行文件（以更新模式传递旧进程 ID、解压路径和目标路径等参数），并在新进程启动后关闭当前进程。方法会记录日志并在遇到错误时安全退出相应步骤，但不会抛出异常给调用方以外的上下文。</remarks>
        /// <param name="version">要安装的版本号，用于定位更新包文件名（与 <see cref="GetLocalUpdateZipFilePath"/> 一致；选择 x64 包时为 InkCanvasForClass.CE.{version}-x64.zip）。</param>
        /// <param name="isInSilence">指示是否以静默模式启动新版本（影响传递给新进程的参数和可能的用户提示）。</param>
        public static bool InstallNewVersionApp(string version, bool isInSilence)
        {
            if (Interlocked.CompareExchange(ref _installHandoffActive, 1, 0) != 0)
            {
                LogHelper.WriteLogToFile(
                    "AutoUpdate | 已有更新安装或版本交接正在进行，拒绝重复启动更新流程",
                    LogHelper.LogType.Warning);
                return false;
            }

            bool wasProcessProtectionEnabled = false;
            bool handoffStarted = false;
            UpdateInstallGate installGate = null;
            try
            {
                wasProcessProtectionEnabled = ProcessProtectionManager.Enabled;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[Update] 读取进程保护当前开关状态失败，将按“未开启”处理并继续安装: {ex.Message}", LogHelper.LogType.Info);
            }

            try
            {
                App.IsUpdateInstalling = true;
                installGate = UpdateInstallGate.TryAcquire(App.RootPath, TimeSpan.FromSeconds(3));
                if (installGate == null)
                {
                    LogHelper.WriteLogToFile(
                        "AutoUpdate | 另一个进程正在准备或安装更新，取消本次更新",
                        LogHelper.LogType.Warning);
                    return false;
                }

                if (wasProcessProtectionEnabled)
                {
                    try { ProcessProtectionManager.DisableSynchronously(); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }

                // 在更新前备份设置文件
                try
                {
                    if (MainWindow.Settings.Advanced.IsAutoBackupBeforeUpdate)
                    {
                        string backupDir = Path.Combine(App.RootPath, "Backups");
                        if (!Directory.Exists(backupDir))
                        {
                            Directory.CreateDirectory(backupDir);
                            LogHelper.WriteLogToFile($"创建备份目录: {backupDir}");
                        }

                        string backupFileName = $"Settings_BeforeUpdate_v{version}_{DateTime.Now:yyyyMMdd_HHmmss}.json";
                        string backupPath = Path.Combine(backupDir, backupFileName);

                        string settingsJson = JsonConvert.SerializeObject(MainWindow.Settings, Formatting.Indented);
                        File.WriteAllText(backupPath, settingsJson);

                        LogHelper.WriteLogToFile($"更新前自动备份设置成功: {backupPath}");
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("更新前自动备份功能已禁用，跳过备份");
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"更新前自动备份设置时出错: {ex.Message}", LogHelper.LogType.Error);
                }

                if (VersionedUpdateManager.IsPreparedInstall(version))
                {
                    ReleaseGpuBeforeHandoff("版本化交接");
                    if (VersionedUpdateManager.TryLaunchPreparedInstall(version, isInSilence, out string launchError))
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 已启动版本 {version} 的版本化更新事务");
                        handoffStarted = true;
                        installGate.Dispose();
                        installGate = null;
                        App.IsAppExitByUser = true;
                        Application.Current.Dispatcher.Invoke(() =>
                        {
                            Application.Current.Shutdown();
                        });
                        return true;
                    }

                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 启动已准备的增量更新失败，将尝试沿用整包安装: {launchError}",
                        LogHelper.LogType.Warning);
                }

                string zipFilePath = GetLocalUpdateZipFilePath(version);
                LogHelper.WriteLogToFile($"AutoUpdate | 检查ZIP文件: {zipFilePath}");

                if (!File.Exists(zipFilePath))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | ZIP文件未找到: {zipFilePath}", LogHelper.LogType.Error);
                    return false;
                }

                FileInfo fileInfo = new FileInfo(zipFilePath);
                if (fileInfo.Length == 0)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | ZIP文件为空，无法继续", LogHelper.LogType.Error);
                    return false;
                }
                LogHelper.WriteLogToFile($"AutoUpdate | ZIP文件大小: {fileInfo.Length} 字节");

                // Legacy/full-package updates always target the shared install root. The package's
                // root launcher + runtimes/_icc_bootstrap payload can then bootstrap a versioned layout,
                // while old flat installations see the same root path they used before.
                string currentAppDir = !string.IsNullOrWhiteSpace(App.InstallRootPath)
                    ? AppPaths.NormalizeDirectory(App.InstallRootPath)
                    : Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
                string appPath = Process.GetCurrentProcess().MainModule.FileName;
                int currentProcessId = Process.GetCurrentProcess().Id;

                LogHelper.WriteLogToFile($"AutoUpdate | 当前应用程序目录: {currentAppDir}");
                LogHelper.WriteLogToFile($"AutoUpdate | 当前进程ID: {currentProcessId}");
                LogHelper.WriteLogToFile($"AutoUpdate | 静默更新模式: {isInSilence}");

                // 每次安装使用独立目录，避免重复触发时误删另一个更新进程正在运行的入口。
                string extractPath = Path.Combine(
                    UpdateStagingPath,
                    $"Extract_{version}_{Guid.NewGuid():N}");

                try
                {
                    Directory.CreateDirectory(extractPath);
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建解压目录: {extractPath}");
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建解压目录失败: {ex.Message}", LogHelper.LogType.Error);
                    return false;
                }

                // 解压ZIP文件
                try
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 开始解压ZIP文件到: {extractPath}");
                    SafeZipExtractor.ExtractZipSafely(zipFilePath, extractPath, overwrite: true);
                    LogHelper.WriteLogToFile("AutoUpdate | ZIP文件解压完成");
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 解压ZIP文件失败: {ex.Message}", LogHelper.LogType.Error);
                    return false;
                }

                // 查找解压后的主程序文件
                string newAppPath = null;
                string[] possibleExeNames = { "InkCanvasForClass.exe", "Ink Canvas.exe", "InkCanvas.exe" };

                foreach (string exeName in possibleExeNames)
                {
                    string testPath = Path.Combine(extractPath, exeName);
                    if (File.Exists(testPath))
                    {
                        newAppPath = testPath;
                        LogHelper.WriteLogToFile($"AutoUpdate | 找到新版本主程序: {newAppPath}");
                        break;
                    }
                }

                if (string.IsNullOrEmpty(newAppPath))
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 在解压目录中未找到主程序文件", LogHelper.LogType.Error);
                    return false;
                }

                if (!TryValidateUpdatePayload(extractPath, version, out string payloadError))
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 解压后的更新包不完整，拒绝启动更新: {payloadError}",
                        LogHelper.LogType.Error);
                    return false;
                }

                // 若当前为 .NET 10 版本化布局而目标包是 .NET 6 扁平包（不含 _icc_bootstrap），
                // .NET 6 的 PerformUpdate 只覆盖核心白名单文件，不会把百余个依赖 DLL 复制到根目录；
                // 这里预先把非核心依赖文件复制到根目录（不触碰用户数据目录），确保切回 .NET 6 后可正常启动。
                TryStageFlatPackageDependenciesForDowngrade(extractPath, currentAppDir);

                // 启动新版本进程
                try
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 准备启动新版本进程: {newAppPath}");

                    // 启动新版本进程（以更新模式）
                    // 只在路径包含空格时才加引号，避免Windows命令行解析将引号后的参数吞入
                    string escExtract = extractPath.TrimEnd('\\').Contains(" ") ? $"\"{extractPath.TrimEnd('\\')}\"" : extractPath.TrimEnd('\\');
                    string escTarget = currentAppDir.TrimEnd('\\').Contains(" ") ? $"\"{currentAppDir.TrimEnd('\\')}\"" : currentAppDir.TrimEnd('\\');
                    string arguments = $"--update-mode --old-process-id={currentProcessId} --extract-path={escExtract} --target-path={escTarget} --target-version={version} --is-silence={isInSilence}";

                    LogHelper.WriteLogToFile($"AutoUpdate | 启动新进程的命令行: {newAppPath} {arguments}");

                    ProcessStartInfo startInfo = new ProcessStartInfo
                    {
                        FileName = newAppPath,
                        Arguments = arguments,
                        UseShellExecute = false,
                        CreateNoWindow = false
                    };

                    if (GpuInkD3D11Engine.LastAdapterNeedsConservativePresent)
                    {
                        startInfo.Environment["INKCANVAS_GPU_INK_PRESENT"] = "bitmap";
                        LogHelper.WriteLogToFile(
                            "AutoUpdate | 已向新进程注入 INKCANVAS_GPU_INK_PRESENT=bitmap（已知兼容性风险适配器）",
                            LogHelper.LogType.Info);
                    }

                    ReleaseGpuBeforeHandoff("整包交接");
                    Process updateProcess = Process.Start(startInfo);
                    if (updateProcess == null)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 启动新版本进程返回 null，取消关闭当前实例", LogHelper.LogType.Error);
                        return false;
                    }
                    LogHelper.WriteLogToFile("AutoUpdate | 新版本进程启动命令已执行");

                    bool failedEarly = false;
                    for (int i = 0; i < 5; i++)
                    {
                        if (updateProcess.HasExited)
                        {
                            int exitCode = -1;
                            try { exitCode = updateProcess.ExitCode; } catch { }
                            // NativeAOT 根启动器在拉起 _icc_bootstrap 子进程后会立即以 0 退出，属于正常交接；
                            // 非 0 退出码说明更新进程本身启动失败，不能关闭当前主程序。
                            if (exitCode != 0)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | 更新进程异常提前退出 (ExitCode={exitCode})，保留当前实例", LogHelper.LogType.Error);
                                failedEarly = true;
                            }
                            else
                            {
                                LogHelper.WriteLogToFile("AutoUpdate | 根启动器已完成更新进程交接 (ExitCode=0)");
                            }
                            break;
                        }
                        Thread.Sleep(100);
                    }
                    updateProcess.Dispose();

                    if (failedEarly)
                        return false;

                    // 关闭当前旧软件进程
                    LogHelper.WriteLogToFile("AutoUpdate | 关闭当前旧软件进程");
                    handoffStarted = true;
                    installGate.Dispose();
                    installGate = null;
                    App.IsAppExitByUser = true;
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        Application.Current.Shutdown();
                    });
                    return true;
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 启动新版本进程时出错: {ex.Message}", LogHelper.LogType.Error);
                    return false;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 准备更新安装时出错: {ex.Message}", LogHelper.LogType.Error);
                if (ex.InnerException != null)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 内部异常: {ex.InnerException.Message}", LogHelper.LogType.Error);
                }
                return false;
            }
            finally
            {
                installGate?.Dispose();
                // 仅在更新交接失败时恢复标志位和进程保护；交接成功后主程序即将退出，不得重新加锁干扰更新进程。
                if (!handoffStarted)
                {
                    App.IsUpdateInstalling = false;
                    Interlocked.Exchange(ref _installHandoffActive, 0);
                    if (wasProcessProtectionEnabled)
                    {
                        try
                        {
                            ProcessProtectionManager.SetEnabled(true);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[Update] 安装失败后恢复进程保护开关状态失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                    }
                }
            }
        }

        internal static bool TryValidateUpdatePayload(
            string payloadRoot,
            string expectedVersion,
            out string error)
        {
            error = null;
            try
            {
                if (string.IsNullOrWhiteSpace(payloadRoot) || !Directory.Exists(payloadRoot))
                {
                    error = "更新包解压目录不存在";
                    return false;
                }

                string normalizedVersion = VersionedUpdateManifest.NormalizeVersion(expectedVersion);
                string bootstrapRoot = Path.Combine(payloadRoot, "runtimes", "_icc_bootstrap");
                if (Directory.Exists(bootstrapRoot))
                {
                    if (string.IsNullOrWhiteSpace(normalizedVersion))
                    {
                        string[] bootstrapApps = Directory.GetDirectories(
                            bootstrapRoot,
                            AppPaths.VersionedAppDirectoryPrefix + "*");
                        if (bootstrapApps.Length != 1)
                        {
                            error = "无法确定运输包中的应用版本";
                            return false;
                        }
                        normalizedVersion = AppPaths.GetVersionFromAppDirectoryName(
                            Path.GetFileName(bootstrapApps[0]));
                    }

                    string bootstrapApp = Path.Combine(
                        bootstrapRoot,
                        AppPaths.VersionedAppDirectoryPrefix + normalizedVersion);
                    if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                            bootstrapApp,
                            normalizedVersion,
                            out _,
                            out _,
                            out string appError))
                    {
                        error = "运输包内应用不完整: " + appError;
                        return false;
                    }
                    if (!File.Exists(Path.Combine(payloadRoot, AppPaths.LauncherFileName)))
                    {
                        error = "运输包根目录缺少启动器";
                        return false;
                    }
                    if (!ValidatePayloadFileMetadataIfPresent(
                            Path.Combine(payloadRoot, AppPaths.LauncherFileName),
                            normalizedVersion,
                            "运输包根启动器",
                            out error))
                    {
                        return false;
                    }
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(normalizedVersion))
                {
                    string directApp = AppPaths.GetVersionedAppDirectory(payloadRoot, normalizedVersion);
                    if (Directory.Exists(directApp))
                    {
                        if (!InstalledVersionManager.TryInspectInstalledAppDirectory(
                                directApp,
                                normalizedVersion,
                                out _,
                                out _,
                                out string directError))
                        {
                            error = "版本目录不完整: " + directError;
                            return false;
                        }
                        if (!File.Exists(Path.Combine(payloadRoot, AppPaths.LauncherFileName)))
                        {
                            error = "更新包根目录缺少启动器";
                            return false;
                        }
                        if (!ValidatePayloadFileMetadataIfPresent(
                                Path.Combine(payloadRoot, AppPaths.LauncherFileName),
                                normalizedVersion,
                                "更新包根启动器",
                                out error))
                        {
                            return false;
                        }
                        return true;
                    }
                }

                string[] possibleExeNames = { "InkCanvasForClass.exe", "Ink Canvas.exe", "InkCanvas.exe" };
                string entryPoint = null;
                foreach (string exeName in possibleExeNames)
                {
                    string candidate = Path.Combine(payloadRoot, exeName);
                    if (File.Exists(candidate))
                    {
                        entryPoint = candidate;
                        break;
                    }
                }
                if (entryPoint == null)
                {
                    error = "未找到主程序入口";
                    return false;
                }
                if (new FileInfo(entryPoint).Length <= 0)
                {
                    error = "主程序入口为空文件";
                    return false;
                }

                string baseName = Path.GetFileNameWithoutExtension(entryPoint);
                string managedDll = Path.Combine(payloadRoot, baseName + ".dll");
                if (!File.Exists(managedDll) &&
                    string.Equals(baseName, "InkCanvasForClass", StringComparison.OrdinalIgnoreCase))
                {
                    managedDll = Path.Combine(payloadRoot, "InkCanvasForClass.dll");
                }

                bool isManaged = File.Exists(managedDll);
                string metadataPath = isManaged ? managedDll : entryPoint;
                if (isManaged)
                {
                    string runtimeConfig = Path.Combine(payloadRoot, baseName + ".runtimeconfig.json");
                    if (!File.Exists(runtimeConfig))
                        runtimeConfig = Path.Combine(payloadRoot, "InkCanvasForClass.runtimeconfig.json");
                    string depsJson = Path.Combine(payloadRoot, baseName + ".deps.json");
                    if (!File.Exists(depsJson))
                        depsJson = Path.Combine(payloadRoot, "InkCanvasForClass.deps.json");
                    if (!File.Exists(runtimeConfig) || !File.Exists(depsJson))
                    {
                        error = "框架依赖安装包缺少 runtimeconfig.json 或 deps.json";
                        return false;
                    }
                }

                if (!ValidatePayloadFileMetadataIfPresent(
                        metadataPath,
                        normalizedVersion,
                        "主程序文件",
                        out error))
                {
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static bool ValidatePayloadFileMetadataIfPresent(
            string filePath,
            string expectedVersion,
            string description,
            out string error)
        {
            error = null;
            if (string.IsNullOrWhiteSpace(expectedVersion) ||
                !AppVersionFormatter.TryReadFileMetadata(
                    filePath,
                    out string metadataReleaseTag,
                    out _,
                    out _))
            {
                return true;
            }
            if (string.Equals(
                    metadataReleaseTag,
                    expectedVersion,
                    StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            error = $"{description}元数据版本 {metadataReleaseTag} 与目标版本 {expectedVersion} 不一致";
            return false;
        }

        private static void TryStageFlatPackageDependenciesForDowngrade(string extractPath, string targetInstallRoot)
        {
            try
            {
                string bootstrapPath = Path.Combine(extractPath, "runtimes", "_icc_bootstrap");
                if (Directory.Exists(bootstrapPath))
                    return; // .NET 10 运输包由启动器完成布局迁移

                bool isVersionedLayout = Directory.Exists(Path.Combine(targetInstallRoot, AppPaths.DataDirectoryName)) &&
                    Directory.EnumerateDirectories(targetInstallRoot, AppPaths.VersionedAppDirectoryPrefix + "*").Any();
                if (!isVersionedLayout)
                    return;

                var reservedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "runtimes", "data", "Configs", "Saves", "Backups", "Logs", "Plugins",
                    "PluginConfigs", "PluginPackages", "PluginMarketCache", "PluginLogs",
                    "Crashes", "Update", "AutoUpdate", "runtime"
                };

                foreach (string file in Directory.GetFiles(extractPath))
                {
                    string name = Path.GetFileName(file);
                    if (UpdateFilesToOverwrite.Contains(name))
                        continue;
                    string dest = Path.Combine(targetInstallRoot, name);
                    try { File.Copy(file, dest, overwrite: true); } catch { }
                }

                foreach (string dir in Directory.GetDirectories(extractPath))
                {
                    string dirName = Path.GetFileName(dir);
                    if (reservedDirectories.Contains(dirName) ||
                        AppPaths.IsVersionedAppDirectoryName(dirName))
                        continue;
                    CopyDirectoryBestEffort(dir, Path.Combine(targetInstallRoot, dirName));
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 预置扁平包依赖文件失败: {ex.Message}", LogHelper.LogType.Warning);
            }
        }

        private static void CopyDirectoryBestEffort(string sourceDir, string destinationDir)
        {
            Directory.CreateDirectory(destinationDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string dest = Path.Combine(destinationDir, Path.GetFileName(file));
                try { File.Copy(file, dest, overwrite: true); } catch { }
            }
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                CopyDirectoryBestEffort(subDir, Path.Combine(destinationDir, Path.GetFileName(subDir)));
            }
        }

        // 安全读取进程退出码（进程句柄可能已失效）
        private static string SafeGetExitCode(Process process)
        {
            try
            {
                return process.HasExited ? process.ExitCode.ToString() : "running";
            }
            catch
            {
                return "unknown";
            }
        }

        // 解析命令行参数值，正确处理带引号和不带引号的情况
        private static string ParseQuotedArgValue(string arg, string prefix)
        {
            string raw = arg.Substring(prefix.Length);
            if (raw.Length >= 2 && raw[0] == '"')
            {
                int closingQuote = raw.IndexOf('"', 1);
                if (closingQuote > 0)
                {
                    return raw.Substring(1, closingQuote - 1);
                }
            }
            return raw.Trim('"');
        }

        // 处理更新模式的启动参数
        public static bool HandleUpdateModeStartup(string[] args)
        {
            try
            {
                // 检查是否以更新模式启动
                if (args.Contains("--update-mode"))
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 检测到更新模式启动");

                    // 解析命令行参数
                    int oldProcessId = -1;
                    string extractPath = null;
                    string targetPath = null;
                    string targetVersion = null;
                    bool isSilence = false;

                    // 记录所有参数用于调试
                    LogHelper.WriteLogToFile($"AutoUpdate | 接收到的命令行参数: {string.Join(" ", args)}");

                    for (int i = 0; i < args.Length; i++)
                    {
                        string arg = args[i];
                        LogHelper.WriteLogToFile($"AutoUpdate | 处理参数 {i}: {arg}");

                        if (arg.StartsWith("--old-process-id="))
                        {
                            string processIdStr = arg.Substring("--old-process-id=".Length);
                            if (int.TryParse(processIdStr, out int pid))
                            {
                                oldProcessId = pid;
                                LogHelper.WriteLogToFile($"AutoUpdate | 解析到老进程ID: {oldProcessId}");
                            }
                        }
                        else if (arg.StartsWith("--extract-path="))
                        {
                            extractPath = ParseQuotedArgValue(arg, "--extract-path=");
                            LogHelper.WriteLogToFile($"AutoUpdate | 解析到解压路径: {extractPath}");
                        }
                        else if (arg.StartsWith("--target-path="))
                        {
                            targetPath = ParseQuotedArgValue(arg, "--target-path=");
                            LogHelper.WriteLogToFile($"AutoUpdate | 解析到目标路径: {targetPath}");
                        }
                        else if (arg.StartsWith("--target-version="))
                        {
                            targetVersion = ParseQuotedArgValue(arg, "--target-version=");
                            LogHelper.WriteLogToFile($"AutoUpdate | 解析到目标版本: {targetVersion}");
                        }
                        else if (arg.StartsWith("--is-silence="))
                        {
                            string silenceStr = arg.Substring("--is-silence=".Length);
                            if (bool.TryParse(silenceStr, out bool silence))
                            {
                                isSilence = silence;
                                LogHelper.WriteLogToFile($"AutoUpdate | 解析到静默模式: {isSilence}");
                            }
                        }
                    }

                    LogHelper.WriteLogToFile($"AutoUpdate | 更新参数 - 老进程ID: {oldProcessId}, 解压路径: {extractPath}, 目标路径: {targetPath}, 静默模式: {isSilence}");

                    if (oldProcessId > 0 && !string.IsNullOrEmpty(extractPath) && !string.IsNullOrEmpty(targetPath))
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 参数验证通过，启动更新任务");
                        // 启动更新任务。更新进程以无窗口模式运行（isUpdateMode 跳过主窗口），
                        // 无论更新成功还是失败，都必须以退出收尾：PerformUpdate 的失败分支只 return，
                        // 若不兜底退出，无窗口的更新进程会永久残留（且持有标准互斥体，阻塞后续正常启动）。
                        // 成功路径在 PerformUpdate 内部自行 Environment.Exit(0)，此 finally 幂等。
                        Task.Run(async () =>
                        {
                            try
                            {
                                await PerformUpdate(
                                    oldProcessId,
                                    extractPath,
                                    targetPath,
                                    targetVersion,
                                    isSilence);
                            }
                            catch (Exception updateEx)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | 更新任务异常退出: {updateEx.Message}", LogHelper.LogType.Error);
                            }
                            finally
                            {
                                Environment.Exit(0);
                            }
                        });
                        return true; // 返回true表示是更新模式
                    }

                    LogHelper.WriteLogToFile($"AutoUpdate | 参数验证失败 - 老进程ID: {oldProcessId}, 解压路径: {extractPath}, 目标路径: {targetPath}", LogHelper.LogType.Error);
                    return false;
                }
                return false; // 返回false表示不是更新模式
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 处理更新模式启动时出错: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        // 执行实际的更新操作
        private static async Task PerformUpdate(
            int oldProcessId,
            string extractPath,
            string targetPath,
            string targetVersion,
            bool isSilence)
        {
            try
            {
                LogHelper.WriteLogToFile("AutoUpdate | 开始执行更新操作");

                // 等待老进程完全退出：事件驱动（WaitForExit 在进程终止瞬间返回），
                // 不再按 1 秒粒度轮询。快设备秒过；慢设备（插件卸载/COM 清理耗时）由上限兜底，
                // 不再出现"固定 30 秒猜短了就把还在正常清理的老进程强杀"的情况。
                LogHelper.WriteLogToFile($"AutoUpdate | 等待老进程 {oldProcessId} 退出（事件驱动，上限 60 秒）");
                bool oldProcessExited = false;

                try
                {
                    using (Process oldProcess = Process.GetProcessById(oldProcessId))
                    {
                        oldProcessExited = oldProcess.WaitForExit(60000);
                    }

                    if (oldProcessExited)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 老进程已退出");
                    }
                }
                catch (ArgumentException)
                {
                    // 进程不存在，说明已经退出
                    LogHelper.WriteLogToFile("AutoUpdate | 老进程已退出（进程不存在）");
                    oldProcessExited = true;
                }

                if (!oldProcessExited)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 等待老进程退出超时，尝试强制结束", LogHelper.LogType.Warning);
                    try
                    {
                        Process oldProcess = Process.GetProcessById(oldProcessId);
                        // 必须杀整个进程树：老进程的 --watchdog 子进程在强杀路径上收不到退出信号，
                        // 若只杀主进程，看门狗会按"异常退出"静默拉起新实例，与更新流程随后启动的
                        // 最终应用并存，表现为更新完成后双开/退出残留。
                        oldProcess.Kill(entireProcessTree: true);
                        // 等待句柄真正终止后再复制文件，替代固定 Sleep(2000)：
                        // 固定等待在进程尚未完全释放文件句柄时照样覆盖失败，在进程提前退出时又白白多等。
                        oldProcess.WaitForExit(5000);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 强制结束老进程失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                string updateDataRoot = Directory.Exists(
                    Path.Combine(targetPath, AppPaths.DataDirectoryName))
                    ? Path.Combine(targetPath, AppPaths.DataDirectoryName)
                    : targetPath;
                using UpdateInstallGate installGate = UpdateInstallGate.TryAcquire(
                    updateDataRoot,
                    TimeSpan.FromSeconds(30));
                if (installGate == null)
                {
                    LogHelper.WriteLogToFile(
                        "AutoUpdate | 另一个更新进程持有安装锁，取消本次更新",
                        LogHelper.LogType.Warning);
                    return;
                }

                if (!TryValidateUpdatePayload(extractPath, targetVersion, out string sourcePayloadError))
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 待安装解压目录校验失败: {sourcePayloadError}",
                        LogHelper.LogType.Error);
                    return;
                }

                // 确保目标目录存在
                if (!Directory.Exists(targetPath))
                {
                    Directory.CreateDirectory(targetPath);
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建目标目录: {targetPath}");
                }

                // 复制文件到目标目录
                LogHelper.WriteLogToFile($"AutoUpdate | 开始复制文件从 {extractPath} 到 {targetPath}");

                try
                {
                    // 使用递归复制方法，支持重试机制
                    bool copySuccess = await CopyDirectoryWithRetryAsync(extractPath, targetPath);
                    if (copySuccess)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 文件复制完成");
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 文件复制失败，部分文件可能无法覆盖", LogHelper.LogType.Error);

                        if (!isSilence)
                        {
                            MessageBox.Show(MainWindowStrings.Main_Update_FilesInUse, MainWindowStrings.Main_Update_FailedTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                        return;
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 文件复制失败: {ex.Message}", LogHelper.LogType.Error);

                    if (!isSilence)
                    {
                        MessageBox.Show(string.Format(MainWindowStrings.Main_Update_CopyError, ex.Message), MainWindowStrings.Main_Update_FailedTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                    return;
                }

                if (!TryValidateUpdatePayload(targetPath, targetVersion, out string targetPayloadError))
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 文件复制后的目标目录校验失败，不启动更新后的程序: {targetPayloadError}",
                        LogHelper.LogType.Error);
                    return;
                }
                // Release before the final launcher migrates legacy root folders into data\.
                installGate.Dispose();

                // 清理临时文件
                try
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 清理临时文件");

                    // 当前 --update-mode 进程可能本身运行在 extractPath 内（无法原地删除自身），
                    // 仅当不在 extractPath 内时才立即删除；其余由 --final-app 启动后的 CleanupTemporaryUpdateData 清理。
                    if (Directory.Exists(extractPath) &&
                        !AppPaths.IsPathWithin(extractPath, AppContext.BaseDirectory))
                    {
                        Directory.Delete(extractPath, true);
                        LogHelper.WriteLogToFile($"AutoUpdate | 删除解压目录: {extractPath}");
                    }

                    // 删除ZIP文件
                    string[] zipFiles = Directory.Exists(UpdateCachePath)
                        ? Directory.GetFiles(UpdateCachePath, "InkCanvasForClass.CE.*.zip")
                        : Array.Empty<string>();
                    foreach (string zip in zipFiles)
                    {
                        try
                        {
                            File.Delete(zip);
                            LogHelper.WriteLogToFile($"AutoUpdate | 删除ZIP文件: {zip}");
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"AutoUpdate | 删除ZIP文件失败: {ex.Message}", LogHelper.LogType.Warning);
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 清理临时文件时出错: {ex.Message}", LogHelper.LogType.Warning);
                }

                LogHelper.WriteLogToFile("AutoUpdate | 更新操作完成");

                // 启动更新后的应用程序
                string newAppPath = Path.Combine(targetPath, "InkCanvasForClass.exe");
                if (File.Exists(newAppPath))
                {
                    try
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 准备启动更新后的应用程序: {newAppPath}");

                        // 获取当前更新进程ID
                        int currentUpdateProcessId = Process.GetCurrentProcess().Id;
                        LogHelper.WriteLogToFile($"AutoUpdate | 当前更新进程ID: {currentUpdateProcessId}");

                        // 创建一个临时标记文件，用于新进程检测更新状态
                        string updateMarkerFile = Path.Combine(targetPath, "update_in_progress.tmp");
                        File.WriteAllText(updateMarkerFile, currentUpdateProcessId.ToString());
                        LogHelper.WriteLogToFile($"AutoUpdate | 创建更新标记文件: {updateMarkerFile}");

                        // 启动更新后的应用程序（标记为最终应用，不受相同进程影响）
                        ProcessStartInfo startInfo = new ProcessStartInfo
                        {
                            FileName = newAppPath,
                            Arguments = "--final-app --skip-mutex-check",
                            WorkingDirectory = targetPath,
                            UseShellExecute = false
                        };

                        Process newProcess = Process.Start(startInfo);
                        LogHelper.WriteLogToFile($"AutoUpdate | 最终应用程序启动成功，PID: {newProcess?.Id}，已标记为最终应用");

                        // 只做启动即崩的短确认（~500ms），不再固定 Sleep(2000)：
                        // 最终应用会读取更新标记文件并事件驱动地等待本进程退出（最长 15 秒），
                        // 本进程故意多活 2 秒只会拖慢更新后的启动，对交接没有额外收益。
                        if (newProcess != null)
                        {
                            for (int i = 0; i < 5; i++)
                            {
                                if (newProcess.HasExited)
                                {
                                    LogHelper.WriteLogToFile($"AutoUpdate | 最终应用启动后立即退出 (ExitCode={SafeGetExitCode(newProcess)})", LogHelper.LogType.Error);
                                    break;
                                }
                                Thread.Sleep(100);
                            }
                            newProcess.Dispose();
                        }

                        // 结束当前更新进程
                        LogHelper.WriteLogToFile("AutoUpdate | 更新流程完成，结束更新进程");

                        // 强制结束当前更新进程
                        try
                        {
                            LogHelper.WriteLogToFile("AutoUpdate | 强制结束更新进程");

                            // 标记为应用主动退出，避免看门狗重启
                            App.IsAppExitByUser = true;

                            // 写入退出信号文件，确保看门狗不会重启
                            try
                            {
                                string watchdogExitSignalFile = Path.Combine(Path.GetTempPath(), "icc_watchdog_exit_" + Process.GetCurrentProcess().Id + ".flag");
                                File.WriteAllText(watchdogExitSignalFile, "exit");
                                LogHelper.WriteLogToFile("AutoUpdate | 已写入看门狗退出信号文件");
                            }
                            catch (Exception ex)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | 写入看门狗退出信号文件失败: {ex.Message}", LogHelper.LogType.Warning);
                            }

                            Environment.Exit(0);
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"AutoUpdate | 结束当前更新进程失败: {ex.Message}", LogHelper.LogType.Error);
                            Environment.Exit(0);
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 启动更新后的应用程序失败: {ex.Message}", LogHelper.LogType.Error);

                        if (!isSilence)
                        {
                            MessageBox.Show(string.Format(MainWindowStrings.Main_Update_LaunchFailed, ex.Message), MainWindowStrings.Main_Update_LaunchFailedTitle, MessageBoxButton.OK, MessageBoxImage.Warning);
                        }
                    }
                }
                else
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 更新后的应用程序文件不存在: {newAppPath}", LogHelper.LogType.Error);

                    if (!isSilence)
                    {
                        MessageBox.Show(string.Format(MainWindowStrings.Main_Update_LaunchNotFound, newAppPath), MainWindowStrings.Main_Update_LaunchNotFoundTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 执行更新操作时出错: {ex.Message}", LogHelper.LogType.Error);

                if (!isSilence)
                {
                    MessageBox.Show(string.Format(MainWindowStrings.Main_Update_Failed, ex.Message), MainWindowStrings.Main_Update_FailedTitle, MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        // 异步复制目录的辅助方法（带重试机制）
        private static async Task<bool> CopyDirectoryWithRetryAsync(string sourceDir, string destinationDir, bool overwriteAllFiles = false)
        {
            var dir = new DirectoryInfo(sourceDir);
            DirectoryInfo[] dirs = dir.GetDirectories();
            bool allFilesCopied = true;

            // 如果目标目录不存在，则创建它
            if (!Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            // 复制文件
            foreach (FileInfo file in dir.GetFiles())
            {
                // 只覆盖指定的文件，跳过其他文件
                if (!overwriteAllFiles && !UpdateFilesToOverwrite.Contains(file.Name))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 跳过文件（不在覆盖列表中）: {file.Name}");
                    continue;
                }

                string targetFilePath = Path.Combine(destinationDir, file.Name);
                bool fileCopied = false;

                LogHelper.WriteLogToFile($"AutoUpdate | 开始覆盖文件: {file.Name}");

                // 重试机制，最多重试3次
                for (int retry = 0; retry < 3; retry++)
                {
                    try
                    {
                        // 如果目标文件存在，先尝试删除
                        if (File.Exists(targetFilePath))
                        {
                            try
                            {
                                File.Delete(targetFilePath);
                            }
                            catch (IOException)
                            {
                                // 文件可能正在使用，等待一下再重试
                                if (retry < 2)
                                {
                                    Thread.Sleep(1000);
                                    continue;
                                }
                            }
                        }

                        await Task.Run(() => file.CopyTo(targetFilePath));
                        fileCopied = true;
                        LogHelper.WriteLogToFile($"AutoUpdate | 文件覆盖成功: {file.Name}");
                        break;
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 复制文件失败 (重试 {retry + 1}/3) {file.FullName} -> {targetFilePath}: {ex.Message}", LogHelper.LogType.Warning);

                        if (retry < 2)
                        {
                            Thread.Sleep(1000); // 等待1秒后重试
                        }
                    }
                }

                if (!fileCopied)
                {
                    allFilesCopied = false;
                    LogHelper.WriteLogToFile($"AutoUpdate | 文件复制最终失败: {file.FullName}", LogHelper.LogType.Error);
                }
            }

            // 递归复制子目录
            foreach (DirectoryInfo subDir in dirs)
            {
                if (!overwriteAllFiles && !UpdateDirectoriesToOverwrite.Contains(subDir.Name))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 跳过目录（不在覆盖列表中）: {subDir.Name}");
                    continue;
                }

                string newDestinationDir = Path.Combine(destinationDir, subDir.Name);
                bool subDirCopied = await CopyDirectoryWithRetryAsync(subDir.FullName, newDestinationDir, overwriteAllFiles: true);
                if (!subDirCopied)
                {
                    allFilesCopied = false;
                }
            }

            return allFilesCopied;
        }

        // 异步复制目录的辅助方法（原版本，保留兼容性）
        private static async Task CopyDirectoryAsync(string sourceDir, string destinationDir, bool overwriteAllFiles = false)
        {
            var dir = new DirectoryInfo(sourceDir);
            DirectoryInfo[] dirs = dir.GetDirectories();

            // 如果目标目录不存在，则创建它
            if (!Directory.Exists(destinationDir))
            {
                Directory.CreateDirectory(destinationDir);
            }

            // 复制文件
            foreach (FileInfo file in dir.GetFiles())
            {
                // 只覆盖指定的文件，跳过其他文件
                if (!overwriteAllFiles && !UpdateFilesToOverwrite.Contains(file.Name))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 跳过文件（不在覆盖列表中）: {file.Name}");
                    continue;
                }

                string targetFilePath = Path.Combine(destinationDir, file.Name);
                try
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 开始覆盖文件: {file.Name}");

                    // 如果目标文件存在且正在使用，先删除
                    if (File.Exists(targetFilePath))
                    {
                        File.Delete(targetFilePath);
                    }

                    await Task.Run(() => file.CopyTo(targetFilePath));
                    LogHelper.WriteLogToFile($"AutoUpdate | 文件覆盖成功: {file.Name}");
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 复制文件失败 {file.FullName} -> {targetFilePath}: {ex.Message}", LogHelper.LogType.Warning);
                    // 继续复制其他文件，不中断整个过程
                }
            }

            // 递归复制子目录
            foreach (DirectoryInfo subDir in dirs)
            {
                if (!overwriteAllFiles && !UpdateDirectoriesToOverwrite.Contains(subDir.Name))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 跳过目录（不在覆盖列表中）: {subDir.Name}");
                    continue;
                }

                string newDestinationDir = Path.Combine(destinationDir, subDir.Name);
                await CopyDirectoryAsync(subDir.FullName, newDestinationDir, overwriteAllFiles: true);
            }
        }

        // 获取远程内容的通用方法
        public static async Task<string> GetRemoteContent(string fileUrl)
        {
            // 检测是否为Windows 7
            var osVersion = Environment.OSVersion;
            bool isWindows7 = osVersion.Version.Major == 6 && osVersion.Version.Minor == 1;

            if (isWindows7)
            {
                // Windows 7使用特殊配置
                using (var handler = new HttpClientHandler())
                {
                    try
                    {
                        // 配置HttpClientHandler以支持Windows 7
                        handler.ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
                            // 只放行"已构建链但系统报 RemoteCertificateChainErrors（含过期/未吊销检查受限）"；
                            // 链不信任、主机名不匹配、UntrustedRoot 等严格错误继续走系统校验，
                            // 避免 MITM 在客户端网络内任意注入"更新包"。
                            sslPolicyErrors == System.Net.Security.SslPolicyErrors.None
                            || sslPolicyErrors == System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors;

                        using (HttpClient client = new HttpClient(handler))
                        {
                            client.Timeout = RequestTimeout;
                            LogHelper.WriteLogToFile($"AutoUpdate | 发送HTTP请求到: {fileUrl}");
                            var downloadTask = client.GetAsync(fileUrl);
                            var timeoutTask = Task.Delay(RequestTimeout);
                            var completedTask = await Task.WhenAny(downloadTask, timeoutTask);
                            if (completedTask == timeoutTask)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | 请求超时 ({RequestTimeout.TotalSeconds}秒)", LogHelper.LogType.Error);
                                return null;
                            }
                            HttpResponseMessage response = await downloadTask;
                            LogHelper.WriteLogToFile($"AutoUpdate | HTTP响应状态: {response.StatusCode}");
                            response.EnsureSuccessStatusCode();
                            string content = await response.Content.ReadAsStringAsync();
                            return content;
                        }
                    }
                    catch (HttpRequestException ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | HTTP请求错误: {ex.Message}", LogHelper.LogType.Error);
                    }
                    catch (TaskCanceledException ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 请求超时: {ex.Message}", LogHelper.LogType.Error);
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 错误: {ex.Message}", LogHelper.LogType.Error);
                    }
                    return null;
                }
            }

            // 其他Windows版本使用标准配置
            using (HttpClient client = new HttpClient())
            {
                try
                {
                    client.Timeout = RequestTimeout;
                    LogHelper.WriteLogToFile($"AutoUpdate | 发送HTTP请求到: {fileUrl}");
                    var downloadTask = client.GetAsync(fileUrl);
                    var timeoutTask = Task.Delay(RequestTimeout);
                    var completedTask = await Task.WhenAny(downloadTask, timeoutTask);
                    if (completedTask == timeoutTask)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 请求超时 ({RequestTimeout.TotalSeconds}秒)", LogHelper.LogType.Error);
                        return null;
                    }
                    HttpResponseMessage response = await downloadTask;
                    LogHelper.WriteLogToFile($"AutoUpdate | HTTP响应状态: {response.StatusCode}");
                    response.EnsureSuccessStatusCode();
                    string content = await response.Content.ReadAsStringAsync();
                    return content;
                }
                catch (HttpRequestException ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | HTTP请求错误: {ex.Message}", LogHelper.LogType.Error);
                }
                catch (TaskCanceledException ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 请求超时: {ex.Message}", LogHelper.LogType.Error);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 错误: {ex.Message}", LogHelper.LogType.Error);
                }
                return null;
            }
        }

        // 使用指定线路组获取更新日志
        public static async Task<string> GetUpdateLogWithLineGroup(UpdateLineGroup group)
        {
            return await GetRemoteContent(group.LogUrl);
        }

        // 获取更新日志（自动选择最快线路组）
        public static async Task<string> GetUpdateLog(UpdateChannel channel = UpdateChannel.Release)
        {
            var group = await GetFastestLineGroup(channel);
            if (group == null) return "# 无法获取更新日志\n\n所有线路均不可用。";
            return await GetUpdateLogWithLineGroup(group);
        }

        // 删除更新文件夹
        public static void DeleteUpdatesFolder()
        {
            VersionedUpdateManager.CleanupTemporaryUpdateData();
        }

        // 版本修复方法，强制下载并安装指定通道的最新版本
        public static async Task<bool> FixVersion(UpdateChannel channel = UpdateChannel.Release)
        {
            try
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 开始修复版本，通道: {channel}");

                // 获取远程版本号（始终下载远程版本，版本修复模式）
                var (remoteVersion, preferredGroup, _) = await CheckForUpdates(channel, true, true);
                if (string.IsNullOrEmpty(remoteVersion))
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 修复版本时获取远程版本失败", LogHelper.LogType.Error);
                    return false;
                }

                LogHelper.WriteLogToFile($"AutoUpdate | 修复版本远程版本: {remoteVersion}");

                var availableGroups = await GetAvailableLineGroupsOrdered(channel);
                var orderedGroups = BuildDownloadGroupOrder(preferredGroup, availableGroups);
                if (orderedGroups.Count == 0)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 修复版本时无可用线路组", LogHelper.LogType.Error);
                    return false;
                }

                if (preferredGroup != null)
                    LogHelper.WriteLogToFile($"AutoUpdate | 修复版本下载优先使用线路组: {preferredGroup.GroupName}");

                // 无论版本是否为最新，都下载远程版本
                bool downloadResult = await DownloadSetupFileWithFallback(remoteVersion, orderedGroups);
                if (!downloadResult)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 修复版本时下载更新失败", LogHelper.LogType.Error);
                    return false;
                }

                // 执行安装，静默模式（仅在成功启动交接进程时由 InstallNewVersionApp 关闭当前实例）
                return InstallNewVersionApp(remoteVersion, true);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | FixVersion错误: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        // 获取所有GitHub历史版本（Release）
        public static async Task<List<(string version, string downloadUrl, string releaseNotes)>> GetAllGithubReleases(UpdateChannel channel = UpdateChannel.Release)
        {
            var result = new List<(string, string, string)>();
            var seenVersions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string repository in GetGithubReleaseHistoryRepositories(channel))
            {
                try
                {
                    string apiUrl = $"https://api.github.com/repos/{repository}/releases?per_page=100";
                    using (var client = new HttpClient())
                    {
                        client.DefaultRequestHeaders.Add("User-Agent", "ICC-CE Auto Updater");
                        client.Timeout = RequestTimeout;
                        LogHelper.WriteLogToFile($"AutoUpdate | 使用GitHub API调用获取历史版本: {repository}");
                        var response = await client.GetStringAsync(apiUrl);
                        var arr = JArray.Parse(response);
                        foreach (var item in arr)
                        {
                            if (!IsGithubReleaseEligibleForCurrentChannel(item, channel))
                                continue;

                            string version = item["tag_name"]?.ToString();
                            if (string.IsNullOrEmpty(version) || seenVersions.Contains(version))
                                continue;

                            string releaseNotes = item["body"]?.ToString();
                            string downloadUrl = PickBrowserDownloadUrlFromRelease(item);
                            if (string.IsNullOrEmpty(downloadUrl)) continue;
                            result.Add((version, downloadUrl, releaseNotes));
                            seenVersions.Add(version);
                        }
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 获取历史版本失败 ({repository}): {ex.Message}",
                        LogHelper.LogType.Warning);
                }
            }
            return result;
        }

        // 测试Windows 7 TLS连接的方法
        public static async Task<bool> TestWindows7TlsConnection()
        {
            try
            {
                // 检测是否为Windows 7
                var osVersion = Environment.OSVersion;
                bool isWindows7 = osVersion.Version.Major == 6 && osVersion.Version.Minor == 1;

                if (!isWindows7)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 当前系统不是Windows 7，跳过TLS连接测试");
                    return true; // 非Windows 7系统直接返回成功
                }

                LogHelper.WriteLogToFile("AutoUpdate | 开始测试Windows 7 TLS连接...");

                // 测试GitHub连接
                string testUrl = $"https://github.com/{GetGithubReleaseRepository(UpdateChannel.Release)}/raw/refs/heads/{GetUpdateBranch()}/AutomaticUpdateVersionControl.txt";

                using (var handler = new HttpClientHandler())
                {
                    handler.ServerCertificateCustomValidationCallback = (sender, cert, chain, sslPolicyErrors) =>
                        sslPolicyErrors == System.Net.Security.SslPolicyErrors.None
                        || sslPolicyErrors == System.Net.Security.SslPolicyErrors.RemoteCertificateChainErrors;

                    using (var client = new HttpClient(handler))
                    {
                        client.Timeout = TimeSpan.FromSeconds(10);
                        var response = await client.GetAsync(testUrl);

                        if (response.IsSuccessStatusCode)
                        {
                            LogHelper.WriteLogToFile("AutoUpdate | Windows 7 TLS连接测试成功");
                            return true;
                        }

                        LogHelper.WriteLogToFile($"AutoUpdate | Windows 7 TLS连接测试失败，状态码: {response.StatusCode}", LogHelper.LogType.Error);
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | Windows 7 TLS连接测试异常: {ex.Message}", LogHelper.LogType.Error);
                return false;
            }
        }

        /// <summary>
        /// 获取指定版本的发布时间
        /// </summary>
        /// <param name="version">版本号</param>
        /// <param name="channel">更新通道</param>
        /// <returns>版本发布时间，如果获取失败则返回null</returns>
        public static async Task<DateTime?> GetVersionReleaseTime(string version, UpdateChannel channel = UpdateChannel.Release)
        {
            try
            {
                var (_, _, _, releaseTime) = await GetGithubReleaseByVersion(version, channel);
                return releaseTime;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 获取版本 {version} 发布时间失败: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
        }

        /// <summary>
        /// 启动手动指定版本的多线路多线程下载并自动安装（用于历史版本回滚等场景）
        /// </summary>
        internal static List<UpdateLineGroup> BuildHistoricalDownloadGroups(string downloadUrl)
        {
            var groups = new List<UpdateLineGroup>();
            if (string.IsNullOrWhiteSpace(downloadUrl)) return groups;
            if (!Uri.TryCreate(downloadUrl.Trim(), UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                return groups;
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            void AddGroup(string groupName, string url)
            {
                if (string.IsNullOrWhiteSpace(url) || !seen.Add(url)) return;
                groups.Add(new UpdateLineGroup
                {
                    GroupName = groupName,
                    DownloadUrlFormat = url,
                    IsDirectDownloadUrl = true
                });
            }

            string exactUrl = uri.AbsoluteUri;
            AddGroup("GitHub历史版本", exactUrl);
            if (string.Equals(uri.Host, "github.com", StringComparison.OrdinalIgnoreCase))
            {
                AddGroup("gh-proxy", "https://gh-proxy.org/" + exactUrl);
                AddGroup("hk.gh-proxy", "https://hk.gh-proxy.org/" + exactUrl);
                AddGroup("edgeone.gh-proxy", "https://edgeone.gh-proxy.org/" + exactUrl);

                Match releasePath = Regex.Match(
                    uri.AbsolutePath,
                    @"^/(?<owner>[^/]+)/(?<repo>[^/]+)/releases/download/(?<rest>.+)$",
                    RegexOptions.IgnoreCase);
                if (releasePath.Success &&
                    string.Equals(releasePath.Groups["repo"].Value, "community-release", StringComparison.OrdinalIgnoreCase))
                {
                    AddGroup(
                        "CNB",
                        $"https://cnb.cool/{releasePath.Groups["owner"].Value}/{releasePath.Groups["repo"].Value}/-/releases/download/{releasePath.Groups["rest"].Value}{uri.Query}");
                }
            }
            return groups;
        }

        public static async Task<bool> StartManualDownloadAndInstall(
            string version,
            UpdateChannel channel,
            Action<double, string> progressCallback = null,
            string downloadUrl = null)
        {
            try
            {
                bool downloadSuccess = false;
                List<UpdateLineGroup> historicalGroups = BuildHistoricalDownloadGroups(downloadUrl);
                if (historicalGroups.Count > 0)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 手动回滚优先使用精确下载地址: {downloadUrl}");
                    downloadSuccess = await DownloadSetupFileWithFallback(
                        version,
                        historicalGroups,
                        progressCallback);
                }

                if (!downloadSuccess)
                {
                    // 兼容旧调用方和旧发布包：没有精确地址时再尝试当前线路组。
                    var groups = await GetAvailableLineGroupsOrdered(channel);
                    downloadSuccess = await DownloadSetupFileWithFallback(version, groups, progressCallback);
                }

                if (!downloadSuccess)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 手动下载版本{version}失败");
                    return false;
                }
                LogHelper.WriteLogToFile($"AutoUpdate | 手动安装版本: {version}");
                return InstallNewVersionApp(version, true);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 手动下载或安装异常: {ex.Message}", LogHelper.LogType.Error);
                progressCallback?.Invoke(0, $"下载异常: {ex.Message}");
                return false;
            }
        }
    }

    internal class AutoUpdateWithSilenceTimeComboBox
    {
        public static ObservableCollection<string> Hours { get; set; } = new ObservableCollection<string>();
        public static ObservableCollection<string> Minutes { get; set; } = new ObservableCollection<string>();

        public static void InitializeAutoUpdateWithSilenceTimeComboBoxOptions(ComboBox startTimeComboBox, ComboBox endTimeComboBox)
        {
            for (int hour = 0; hour <= 23; ++hour)
            {
                Hours.Add(hour.ToString("00"));
            }
            for (int minute = 0; minute <= 59; minute += 20)
            {
                Minutes.Add(minute.ToString("00"));
            }
            startTimeComboBox.ItemsSource = Hours.SelectMany(h => Minutes.Select(m => $"{h}:{m}"));
            endTimeComboBox.ItemsSource = Hours.SelectMany(h => Minutes.Select(m => $"{h}:{m}"));
        }

        public static bool CheckIsInSilencePeriod(string startTime, string endTime)
        {
            if (startTime == endTime) return true;
            DateTime currentTime = DateTime.Now;

            DateTime StartTime = DateTime.ParseExact(startTime, "HH:mm", null);
            DateTime EndTime = DateTime.ParseExact(endTime, "HH:mm", null);
            if (StartTime <= EndTime)
            { // 单日时间段
                return currentTime >= StartTime && currentTime <= EndTime;
            }  // 跨越两天的时间段
            return currentTime >= StartTime || currentTime <= EndTime;
        }
    }
}
