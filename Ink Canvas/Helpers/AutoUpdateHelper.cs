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
using System.Security.Cryptography;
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
        private static readonly string updatesFolderPath = Path.Combine(AppContext.BaseDirectory, "AutoUpdate");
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
            // Stable migration releases (.6 net6 / .7 net10) stay in the
            // original community repository. Preview/beta successors are
            // served by community-update.
            return channel == UpdateChannel.Release
                ? "InkCanvasForClass/community"
                : "InkCanvasForClass/community-update";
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
                    try { cts?.Cancel(); } catch { }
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
            try { cts?.Dispose(); } catch { }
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
            // 1.8.1.7+ only ships framework-dependent packages. The 1.8.1.6
            // bridge also forces this family while handing off to net10.
            if (GetUpdateBranch() == "net6" || IsRuntimeRepairRequired()) return false;

            try
            {
                var configured = MainWindow.Settings?.Startup?.UpdatePackageRuntime ?? UpdatePackageRuntime.Auto;
                if (configured == UpdatePackageRuntime.SelfContained) return true;
                if (configured == UpdatePackageRuntime.FrameworkDependent) return false;
            }
            catch
            {
            }
#if SELF_CONTAINED_BUILD
            return true;
#else
            return false;
#endif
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
            // In the 1.8.1.6 net6 migration bridge, Auto means "continue to
            // the net10 successor". Users can still explicitly pin net6.
            return "net10";
#endif
        }

        internal static bool UsesPolicyControlledUpdates(string version)
        {
            if (!TryParseReleaseVersion(version, out _, out string preReleaseChannel, out _))
                return false;
            if (!string.IsNullOrEmpty(preReleaseChannel))
                return false;
            return CompareReleaseVersions(version, PolicyControlledMinimumVersion) >= 0;
        }

        internal static bool CurrentBuildUsesPolicyControlledUpdates()
        {
            return UsesPolicyControlledUpdates(GetCurrentReleaseVersion());
        }

        internal static bool IsRunningNet10Build()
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

        internal static UpdateChannel GetEffectiveUpdateChannel(UpdateChannel channel)
        {
            // Explicit net6 clients stay on the stable-only net6 feed. The
            // net10 handoff keeps the selected channel so the bridge can see
            // future community-update preview/beta migration releases.
            if (GetUpdateBranch() == "net6")
                return UpdateChannel.Release;
            return channel;
        }

        private static bool IsNet6UpdateBranchSelected()
        {
            return GetUpdateBranch() == "net6";
        }

        private static string GetBetaUpdateBranch()
        {
            return IsNet6UpdateBranchSelected() ? "net6" : "main";
        }

        private static string GetUpdatePackageRuntimeSuffix()
        {
            return GetUpdateBranch() == "net10" ? "-net10" : "-net6";
        }

        private static string GetUpdatePackageSuffix(
            UpdatePackageArchitecture architecture,
            bool isSelfContained,
            bool includeRuntimeSuffix = true)
        {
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
                            ? "-x86"
                            : "-x64");
            return includeRuntimeSuffix ? suffix + GetUpdatePackageRuntimeSuffix() : suffix;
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

        // 线路组模板里用 {stable}/{beta} 占位，按当前选择的 .NET 版本替换成实际分支
        private static string ApplyUpdateBranch(string url)
        {
            if (string.IsNullOrEmpty(url)) return url;
            return url.Replace("{stable}", GetUpdateBranch()).Replace("{beta}", GetBetaUpdateBranch());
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

        private static string GetCurrentReleaseVersion()
        {
            try
            {
                string informationalVersion = Assembly.GetExecutingAssembly()
                    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
                    .InformationalVersion;
                if (!string.IsNullOrWhiteSpace(informationalVersion))
                {
                    int metadataIndex = informationalVersion.IndexOf('+');
                    string candidate = metadataIndex > 0
                        ? informationalVersion.Substring(0, metadataIndex)
                        : informationalVersion;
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
            return Path.Combine(updatesFolderPath, name);
        }

        public static string GetLocalUpdateZipFilePath(string version)
        {
            return Path.Combine(updatesFolderPath, GetUpdateZipFileName(version));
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

        internal static bool IsGithubReleaseEligibleForCurrentChannel(JToken release, UpdateChannel channel)
        {
            if (release == null) return false;
            if (release["draft"]?.Value<bool>() == true) return false;

            channel = GetEffectiveUpdateChannel(channel);
            bool isPrerelease = release["prerelease"]?.Value<bool>() == true;
            string body = release["body"]?.ToString();
            bool hasChannelMarker = !string.IsNullOrWhiteSpace(body) &&
                                    body.IndexOf("<!-- icc-update-channel:", StringComparison.OrdinalIgnoreCase) >= 0;
            UpdateChannel? markedChannel = null;
            if (hasChannelMarker)
            {
                Match match = Regex.Match(
                    body,
                    @"<!--\s*icc-update-channel:\s*(stable|beta|preview)\s*-->",
                    RegexOptions.IgnoreCase);
                if (!match.Success) return false;
                switch (match.Groups[1].Value.ToLowerInvariant())
                {
                    case "stable":
                        markedChannel = UpdateChannel.Release;
                        break;
                    case "beta":
                        markedChannel = UpdateChannel.Beta;
                        break;
                    case "preview":
                        markedChannel = UpdateChannel.Preview;
                        break;
                }
                if (!markedChannel.HasValue || markedChannel.Value != channel) return false;
            }

            if (channel == UpdateChannel.Release)
            {
                if (isPrerelease) return false;
            }
            else
            {
                if (!hasChannelMarker || !isPrerelease) return false;
            }

            string version = release["tag_name"]?.ToString();
            return !string.IsNullOrWhiteSpace(version) &&
                   !string.IsNullOrWhiteSpace(PickBrowserDownloadUrlFromRelease(release));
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
            // SHA256 校验文件地址格式（带{0}占位符），可选。release 流水线配发 .sha256 文件时填写。
            // 填了则下载 zip 后立即 GET sha256 并严格校验；未填时按 RequireIntegrity 决定是否拒绝。
            public string Sha256UrlFormat { get; set; }
            // 该线路是否强制要求完整性校验。未配 Sha256UrlFormat 但 RequireIntegrity=true 时，
            // 下载完成会拒绝解压 + 安装并报错，防止第三方镜像被攻破后任意代码执行。
            public bool RequireIntegrity { get; set; }
            public bool IsDirectDownloadUrl { get; set; }
            public string PolicyReleaseTag { get; set; }
            public bool IsPolicyControlled { get; set; }
            public UpdatePolicySeverity? PolicySeverity { get; set; }
            public string PolicyReason { get; set; }
        }

        // 通道-线路组映射
        public static readonly Dictionary<UpdateChannel, List<UpdateLineGroup>> ChannelLineGroups = new Dictionary<UpdateChannel, List<UpdateLineGroup>>
        {
            { UpdateChannel.Release, new List<UpdateLineGroup>
                {
                    new UpdateLineGroup
                    {
                        GroupName = "GitHub主线",
                        VersionUrl = "https://github.com/InkCanvasForClass/community/raw/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        // GitHub release 流水线配发 sha256 后激活严格校验。
                        // 注：当前 sha256 文件未发布时该字段为 null，跳过校验；配发后填值即可启用。
                        // Sha256UrlFormat = "https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip.sha256",
                        LogUrl = "https://github.com/InkCanvasForClass/community/raw/refs/heads/{stable}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "bgithub备用",
                        VersionUrl = "https://bgithub.xyz/InkCanvasForClass/community/raw/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://bgithub.xyz/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community/raw/refs/heads/{stable}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "kkgithub线路",
                        VersionUrl = "https://kkgithub.com/InkCanvasForClass/community/raw/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://kkgithub.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://kkgithub.com/InkCanvasForClass/community/raw/refs/heads/{stable}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "智教联盟",
                        DownloadUrlFormat = "https://get.smart-teach.cn/d/Ningbo-S3/shared/jiangling/community/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community/raw/refs/heads/{stable}/UpdateLog.md",
                        // 第三方私有镜像：未配 sha256 时拒绝安装，防止镜像被攻破任意代码执行。
                        RequireIntegrity = true
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "inkeys",
                        DownloadUrlFormat = "https://iccce.inkeys.top/Release/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community/raw/refs/heads/{stable}/UpdateLog.md",
                        RequireIntegrity = true
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "gh-proxy",
                        VersionUrl = "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "hk.gh-proxy",
                        VersionUrl = "https://hk.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://hk.gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://hk.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "cdn.gh-proxy",
                        VersionUrl = "https://cdn.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://cdn.gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://cdn.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "edgeone.gh-proxy",
                        VersionUrl = "https://edgeone.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://edgeone.gh-proxy.org/https://github.com/InkCanvasForClass/community/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://edgeone.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community/refs/heads/{stable}/UpdateLog.md"
                    }
                }
            },
            { UpdateChannel.Preview, new List<UpdateLineGroup>
                {
                    new UpdateLineGroup
                    {
                        GroupName = "GitHub主线",
                        VersionUrl = "https://github.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://github.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "bgithub备用",
                        VersionUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://bgithub.xyz/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "kkgithub线路",
                        VersionUrl = "https://kkgithub.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://kkgithub.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://kkgithub.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "智教联盟",
                        DownloadUrlFormat = "https://get.smart-teach.cn/d/Ningbo-S3/shared/jiangling/community-beta/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md",
                        RequireIntegrity = true
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "inkeys",
                        DownloadUrlFormat = "https://iccce.inkeys.top/Beta/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md",
                        RequireIntegrity = true
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "gh-proxy",
                        VersionUrl = "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "hk.gh-proxy",
                        VersionUrl = "https://hk.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://hk.gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://hk.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "cdn.gh-proxy",
                        VersionUrl = "https://cdn.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://cdn.gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://cdn.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "edgeone.gh-proxy",
                        VersionUrl = "https://edgeone.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://edgeone.gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://edgeone.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    }
                }
            },
            { UpdateChannel.Beta, new List<UpdateLineGroup>
                {
                    new UpdateLineGroup
                    {
                        GroupName = "GitHub主线",
                        VersionUrl = "https://github.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://github.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "bgithub备用",
                        VersionUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://bgithub.xyz/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "kkgithub线路",
                        VersionUrl = "https://kkgithub.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://kkgithub.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://kkgithub.com/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "智教联盟",
                        DownloadUrlFormat = "https://get.smart-teach.cn/d/Ningbo-S3/shared/jiangling/community-beta/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md",
                        RequireIntegrity = true
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "inkeys",
                        DownloadUrlFormat = "https://iccce.inkeys.top/Beta/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://bgithub.xyz/InkCanvasForClass/community-beta/raw/refs/heads/{beta}/UpdateLog.md",
                        RequireIntegrity = true
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "gh-proxy",
                        VersionUrl = "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "hk.gh-proxy",
                        VersionUrl = "https://hk.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://hk.gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://hk.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "cdn.gh-proxy",
                        VersionUrl = "https://cdn.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://cdn.gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://cdn.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    },
                    new UpdateLineGroup
                    {
                        GroupName = "edgeone.gh-proxy",
                        VersionUrl = "https://edgeone.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = "https://edgeone.gh-proxy.org/https://github.com/InkCanvasForClass/community-beta/releases/download/{0}/InkCanvasForClass.CE.{0}.zip",
                        LogUrl = "https://edgeone.gh-proxy.org/https://raw.githubusercontent.com/InkCanvasForClass/community-beta/refs/heads/{beta}/UpdateLog.md"
                    }
                }
            }
        };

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

            var inkeysGroup = orderedGroups.FirstOrDefault(g => g.GroupName == "inkeys");
            if (inkeysGroup != null)
            {
                orderedGroups.Remove(inkeysGroup);
                orderedGroups.Insert(0, inkeysGroup);
                LogHelper.WriteLogToFile("AutoUpdate | inkeys线路组已默认优先");
            }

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
            if (group.GroupName == "智教联盟" || group.GroupName == "inkeys")
            {
                try
                {
                    if (!string.IsNullOrEmpty(group.DownloadUrlFormat))
                    {
                        var testUrl = group.DownloadUrlFormat.Replace("{0}", "test");
                        return AppendUpdatePackageSuffixBeforeZipExtension(testUrl);
                    }
                }
                catch
                {
                    return null;
                }
            }

            return group.VersionUrl;
        }

        private static async Task<(UpdateLineGroup group, long delay)> MeasureLineGroupDelayAsync(UpdateLineGroup group, string testUrl)
        {
            var delay = group.GroupName == "智教联盟" || group.GroupName == "inkeys"
                ? await GetDownloadUrlDelay(testUrl)
                : await GetUrlDelay(testUrl);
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
                string overrideBranch = GetUpdateBranch();
                string repositoryUrl = $"https://github.com/{repository}";
                return new List<UpdateLineGroup>
                {
                    new UpdateLineGroup
                    {
                        GroupName = "GitHub主线（测试仓库）",
                        VersionUrl = $"{repositoryUrl}/raw/refs/heads/{overrideBranch}/AutomaticUpdateVersionControl.txt",
                        DownloadUrlFormat = $"{repositoryUrl}/releases/download/{{0}}/InkCanvasForClass.CE.{{0}}.zip",
                        LogUrl = $"{repositoryUrl}/raw/refs/heads/{overrideBranch}/UpdateLog.md"
                    }
                };
            }

            channel = GetEffectiveUpdateChannel(channel);
            if (channel == UpdateChannel.Release)
            {
                string migrationBranch = GetUpdateBranch() == "net6"
                    ? "net6"
                    : "net10";
                return BuildCommunityUpdateLineGroups(
                    "InkCanvasForClass/community",
                    migrationBranch);
            }
            return BuildCommunityUpdateLineGroups(
                "InkCanvasForClass/community-update",
                channel == UpdateChannel.Beta ? "beta" : "preview");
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
                    PolicyReleaseTag = releaseTag
                },
                new UpdateLineGroup
                {
                    GroupName = "CNB",
                    DownloadUrlFormat = "https://cnb.cool/InkCanvasForClass/community-release/-/" + downloadPath,
                    PolicyReleaseTag = releaseTag
                },
                new UpdateLineGroup
                {
                    GroupName = "gh-proxy",
                    DownloadUrlFormat = "https://gh-proxy.org/https://github.com/InkCanvasForClass/community-release/" + downloadPath,
                    PolicyReleaseTag = releaseTag
                },
                new UpdateLineGroup
                {
                    GroupName = "hk.gh-proxy",
                    DownloadUrlFormat = "https://hk.gh-proxy.org/https://github.com/InkCanvasForClass/community-release/" + downloadPath,
                    PolicyReleaseTag = releaseTag
                }
            };
        }

        private static List<UpdateLineGroup> BuildCommunityUpdateLineGroups(
            string repository,
            string branch)
        {
            string github = $"https://github.com/{repository}";
            string raw = $"https://raw.githubusercontent.com/{repository}";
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
                    LogUrl = $"{github}/raw/refs/heads/{logPath}"
                },
                new UpdateLineGroup
                {
                    GroupName = "gh-proxy",
                    VersionUrl = $"https://gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://gh-proxy.org/{raw}/refs/heads/{logPath}"
                },
                new UpdateLineGroup
                {
                    GroupName = "hk.gh-proxy",
                    VersionUrl = $"https://hk.gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://hk.gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://hk.gh-proxy.org/{raw}/refs/heads/{logPath}"
                },
                new UpdateLineGroup
                {
                    GroupName = "cdn.gh-proxy",
                    VersionUrl = $"https://cdn.gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://cdn.gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://cdn.gh-proxy.org/{raw}/refs/heads/{logPath}"
                },
                new UpdateLineGroup
                {
                    GroupName = "edgeone.gh-proxy",
                    VersionUrl = $"https://edgeone.gh-proxy.org/{raw}/refs/heads/{versionPath}",
                    DownloadUrlFormat = $"https://edgeone.gh-proxy.org/{github}/{downloadPath}",
                    LogUrl = $"https://edgeone.gh-proxy.org/{raw}/refs/heads/{logPath}"
                }
            };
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

        private static async Task<long> GetDownloadUrlDelay(string url)
        {
            try
            {
                var osVersion = Environment.OSVersion;
                bool isWindows7 = osVersion.Version.Major == 6 && osVersion.Version.Minor == 1;

                if (isWindows7)
                {
                    using (var handler = new HttpClientHandler())
                    {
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
                            return sw.ElapsedMilliseconds;
                        }
                    }
                }
                else
                {
                    using (var client = new HttpClient())
                    {
                        client.Timeout = TimeSpan.FromSeconds(5);
                        var sw = Stopwatch.StartNew();
                        var resp = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, url));
                        sw.Stop();
                        return sw.ElapsedMilliseconds;
                    }
                }
            }
            catch
            {
                return -1;
            }
        }

        // 获取远程版本号
        private static async Task<string> GetRemoteVersion(string fileUrl)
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
                            content = content.Trim();

                            // 如果内容包含HTML（可能是GitHub页面而不是原始内容），尝试提取版本号
                            if (content.Contains("<html") || content.Contains("<!DOCTYPE"))
                            {
                                LogHelper.WriteLogToFile("AutoUpdate | 收到HTML内容而不是原始版本号 - 尝试提取版本");
                                int startPos = content.IndexOf("<table");
                                if (startPos > 0)
                                {
                                    int endPos = content.IndexOf("</table>", startPos);
                                    if (endPos > startPos)
                                    {
                                        string tableContent = content.Substring(startPos, endPos - startPos);
                                        var match = Regex.Match(tableContent, @"(\d+\.\d+\.\d+(\.\d+)?)");
                                        if (match.Success)
                                        {
                                            content = match.Groups[1].Value;
                                            LogHelper.WriteLogToFile($"AutoUpdate | 从HTML提取版本: {content}");
                                        }
                                        else
                                        {
                                            LogHelper.WriteLogToFile("AutoUpdate | 无法从HTML内容提取版本");
                                            return null;
                                        }
                                    }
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
                        int startPos = content.IndexOf("<table");
                        if (startPos > 0)
                        {
                            int endPos = content.IndexOf("</table>", startPos);
                            if (endPos > startPos)
                            {
                                string tableContent = content.Substring(startPos, endPos - startPos);
                                var match = Regex.Match(tableContent, @"(\d+\.\d+\.\d+(\.\d+)?)");
                                if (match.Success)
                                {
                                    content = match.Groups[1].Value;
                                    LogHelper.WriteLogToFile($"AutoUpdate | 从HTML提取版本: {content}");
                                }
                                else
                                {
                                    LogHelper.WriteLogToFile("AutoUpdate | 无法从HTML内容提取版本");
                                    return null;
                                }
                            }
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
                channel = GetEffectiveUpdateChannel(channel);
                string apiUrl = GetGithubReleasesApiUrl(channel);
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "ICC-CE Auto Updater");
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

        // 通过GitHub API获取最新Release信息
        private static async Task<(string version, string downloadUrl, string releaseNotes, DateTime? releaseTime)> GetLatestGithubRelease(UpdateChannel channel)
        {
            try
            {
                channel = GetEffectiveUpdateChannel(channel);
                string apiUrl = GetGithubReleasesApiUrl(channel) + "?per_page=30";
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "ICC-CE Auto Updater");
                    LogHelper.WriteLogToFile($"AutoUpdate | 使用GitHub API调用: {apiUrl}");
                    var response = await client.GetStringAsync(apiUrl);
                    var releases = JArray.Parse(response);

                    string bestVersion = null;
                    string bestDownloadUrl = null;
                    string bestReleaseNotes = null;
                    DateTime? bestReleaseTime = null;
                    foreach (JToken release in releases)
                    {
                        if (!IsGithubReleaseEligibleForCurrentChannel(release, channel)) continue;

                        string version = release["tag_name"]?.ToString();
                        string downloadUrl = PickBrowserDownloadUrlFromRelease(release);
                        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(downloadUrl)) continue;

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

        private static async Task<(bool handled, string remoteVersion, UpdateLineGroup lineGroup, string releaseNotes, DateTime? releaseTime)> CheckSmartUpdate(UpdateChannel channel, bool alwaysGetRemote, bool isVersionFix)
        {
            if (TryGetUpdateRepositoryOverride(out _))
            {
                LogHelper.WriteLogToFile(
                    "AutoUpdate | 已配置测试更新仓库，跳过智慧更新 API 并只使用 GitHub 测试仓库",
                    LogHelper.LogType.Info);
                return (false, null, null, null, null);
            }

            string localVersion = GetCurrentReleaseVersion();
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
                    IsDirectDownloadUrl = true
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

                if (!isVersionFix)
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
            bool isVersionFix)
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
                $"AutoUpdatePolicy | source={fetch.Source ?? "unknown"}, cache={fetch.UsedCache}, revision={fetch.Policy.Revision}, status={decision.Status}, severity={decision.Severity}");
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
        public static async Task<(string remoteVersion, UpdateLineGroup lineGroup, string releaseNotes)> CheckForUpdates(UpdateChannel channel = UpdateChannel.Release, bool alwaysGetRemote = false, bool isVersionFix = false)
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
                        isVersionFix);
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

                        // 检查是否应该根据用户优先级推送更新（版本修复功能不受限制）
                        if (!isVersionFix && !repairCurrentVersion && !runtimeRepairRequired)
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
                            LogHelper.WriteLogToFile(runtimeRepairRequired
                                ? "AutoUpdate | 运行时修复模式，跳过分级策略检查"
                                : "AutoUpdate | 版本修复模式，跳过分级策略检查");
                        }

                        LogHelper.WriteLogToFile($"AutoUpdate | 准备安装更新 {apiVersion}");
                        UpdateLineGroup availableGroup = !string.IsNullOrWhiteSpace(apiDownloadUrl)
                            ? new UpdateLineGroup
                            {
                                GroupName = "GitHub Releases API",
                                VersionUrl = apiDownloadUrl,
                                DownloadUrlFormat = apiDownloadUrl,
                                IsDirectDownloadUrl = true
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
                // 2. 回退到原有txt方案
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
                    string remoteVersion = await GetRemoteVersion(group.VersionUrl);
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

                            // 检查是否应该根据用户优先级推送更新（版本修复功能不受限制）
                            if (!isVersionFix && !repairCurrentVersion && !runtimeRepairRequired)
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
                                LogHelper.WriteLogToFile(runtimeRepairRequired
                                    ? "AutoUpdate | 运行时修复模式，跳过分级策略检查"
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

        // 获取智教联盟真实下载地址
        private static async Task<string> GetZhijiaoRealDownloadUrl(string url)
        {
            try
            {
                using (var handler = new HttpClientHandler { AllowAutoRedirect = false })
                using (var client = new HttpClient(handler))
                {
                    client.Timeout = RequestTimeout;
                    var resp = await client.GetAsync(url);
                    // 优先取Location头
                    if (resp.StatusCode == HttpStatusCode.Found || resp.StatusCode == HttpStatusCode.Redirect || resp.StatusCode == HttpStatusCode.MovedPermanently)
                    {
                        if (resp.Headers.Location != null)
                        {
                            var realUrl = resp.Headers.Location.ToString();
                            if (realUrl.Contains(" ")) realUrl = realUrl.Replace(" ", "%20");
                            return realUrl;
                        }
                    }
                    // 有些服务器直接返回真实地址在内容里
                    var content = await resp.Content.ReadAsStringAsync();
                    if (Uri.IsWellFormedUriString(content.Trim(), UriKind.Absolute))
                    {
                        var realUrl = content.Trim();
                        if (realUrl.Contains(" ")) realUrl = realUrl.Replace(" ", "%20");
                        return realUrl;
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 获取智教联盟真实下载地址失败: {ex.Message}", LogHelper.LogType.Error);
            }
            return null;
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
                    try { File.Delete(statusFilePath); } catch { }
                    LogHelper.WriteLogToFile("AutoUpdate | 状态文件存在但 zip 缺失，重新下载", LogHelper.LogType.Warning);
                }

                // 确保更新目录存在
                if (!Directory.Exists(updatesFolderPath))
                {
                    Directory.CreateDirectory(updatesFolderPath);
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建更新目录: {updatesFolderPath}");
                }

                string zipFilePath = GetLocalUpdateZipFilePath(version);
                LogHelper.WriteLogToFile($"AutoUpdate | 目标文件路径: {zipFilePath}");

                SaveDownloadStatus(false);

                // 优先尝试"inkeys"线路组
                var inkeysGroup = groups.FirstOrDefault(g => g.GroupName == "inkeys");
                if (inkeysGroup != null)
                {
                    groups.Remove(inkeysGroup);
                    groups.Insert(0, inkeysGroup);
                    LogHelper.WriteLogToFile("AutoUpdate | 下载时优先尝试inkeys线路组");
                }

                // 依次尝试每个线路组
                CancellationToken groupLoopToken = session.Token;
                foreach (var group in groups)
                {
                    if (groupLoopToken.IsCancellationRequested)
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | 用户已取消，停止尝试后续线路组");
                        break;
                    }

                    string url = group.DownloadUrlFormat != null && group.DownloadUrlFormat.Contains("{0}")
                        ? string.Format(group.DownloadUrlFormat, version)
                        : group.DownloadUrlFormat;
                    if (string.IsNullOrWhiteSpace(url))
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} 缺少下载地址，跳过", LogHelper.LogType.Warning);
                        continue;
                    }
                    if (!group.IsDirectDownloadUrl)
                    {
                        url = AppendUpdatePackageSuffixBeforeZipExtension(url);
                    }
                    // 智教联盟需要先获取真实下载地址
                    if (group.GroupName == "智教联盟")
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 获取智教联盟真实下载地址: {url}");
                        var realUrl = await GetZhijiaoRealDownloadUrl(url);
                        if (string.IsNullOrEmpty(realUrl))
                        {
                            LogHelper.WriteLogToFile("AutoUpdate | 智教联盟真实下载地址获取失败，跳过", LogHelper.LogType.Warning);
                            progressCallback?.Invoke(0, "智教联盟真实下载地址获取失败，跳过");
                            continue;
                        }
                        url = realUrl;
                        LogHelper.WriteLogToFile($"AutoUpdate | 智教联盟真实下载地址: {url}");
                    }
                    // inkeys线路组直接使用下载地址，无需特殊处理
                    else if (group.GroupName == "inkeys")
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 使用inkeys线路组下载地址: {url}");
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
                        // SHA256 完整性校验。
                        // 线路组配发了 Sha256UrlFormat 时 GET sha256 严格校验；
                        // 未配发但 RequireIntegrity=true（第三方私有镜像）则拒绝安装；
                        // 未配发且非 RequireIntegrity 时通过但记日志，提醒运维尽快补 sha256。
                        bool integrityConfirmed = await TryVerifyDownloadSha256Async(group, version, zipFilePath, progressCallback);
                        if (!integrityConfirmed)
                        {
                            LogHelper.WriteLogToFile($"AutoUpdate | 线路组 {group.GroupName} SHA256 校验失败，跳过", LogHelper.LogType.Warning);
                            try { File.Delete(zipFilePath); } catch { }
                            SaveDownloadStatus(false);
                            continue;
                        }

                        SaveDownloadStatus(true);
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
                                            try { File.Delete(tempPath); } catch { }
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
                catch (IOException) { try { Thread.Sleep(500); } catch { } }
                catch { return; }
            }
        }

        /// <summary>
        /// 验证下载包 SHA256：根据 UpdateLineGroup.Sha256UrlFormat 配置决定行为。
        /// 返回 true 表示通过（齐 SHA256 + 匹配 / 或 RequireIntegrity=false 无文件）；
        /// 返回 false 表示拒绝（齐 SHA256 但不匹配 / 或 RequireIntegrity=true 但未配 sha256）。
        /// </summary>
        private static async Task<bool> TryVerifyDownloadSha256Async(UpdateLineGroup group, string version, string zipFilePath, Action<double, string> progressCallback)
        {
            try
            {
                if (string.IsNullOrEmpty(group?.Sha256UrlFormat))
                {
                    if (group.RequireIntegrity)
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 线路组 {group.GroupName} 要求完整性校验但未配置 Sha256UrlFormat，拒绝更新以防镜像被攻破。请联系发布方配发 .sha256 文件后启用。",
                            LogHelper.LogType.Error);
                        progressCallback?.Invoke(0, "该线路未发布 SHA256 校验文件，已拒绝（防止镜像被攻破）");
                    }
                    else
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 线路组 {group.GroupName} 未配发 SHA256 校验文件，跳过完整性校验（建议发布方补 .sha256 文件）",
                            LogHelper.LogType.Warning);
                        return true;
                    }
                    return false;
                }

                var shaUrl = group.Sha256UrlFormat.Contains("{0}")
                    ? string.Format(group.Sha256UrlFormat, version)
                    : group.Sha256UrlFormat;
                if (group.GroupName != StartupStrings.SmartUpdate)
                    shaUrl = AppendUpdatePackageSuffixBeforeZipExtension(shaUrl);

                string expectedHash;
                using (var client = new HttpClient())
                {
                    client.Timeout = TimeSpan.FromSeconds(10);
                    client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/120.0");
                    var shaResp = await client.GetAsync(shaUrl);
                    if (!shaResp.IsSuccessStatusCode)
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 无法获取 SHA256 文件（{shaUrl}），状态码 {(int)shaResp.StatusCode}",
                            LogHelper.LogType.Error);
                        return false;
                    }
                    var shaText = (await shaResp.Content.ReadAsStringAsync()).Trim();
                    // 兼容 `<hash>  filename` 格式（sha256sum 标准输出）
                    var firstSpace = shaText.IndexOfAny(new[] { ' ', '\t' });
                    expectedHash = firstSpace > 0 ? shaText[..firstSpace] : shaText;
                }
                expectedHash = expectedHash.Replace("-", "").ToLowerInvariant();
                if (expectedHash.Length != 64)
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | SHA256 文件格式异常，长度 {expectedHash.Length}：{expectedHash}",
                        LogHelper.LogType.Error);
                    return false;
                }

                string actualHash;
                using (var sha = System.Security.Cryptography.SHA256.Create())
                using (var stream = File.OpenRead(zipFilePath))
                {
                    actualHash = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "").ToLowerInvariant();
                }

                if (!string.Equals(expectedHash, actualHash, StringComparison.OrdinalIgnoreCase))
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | SHA256 校验失败: 期望 {expectedHash}，实际 {actualHash}（线路 {group.GroupName}）",
                        LogHelper.LogType.Error);
                    return false;
                }

                LogHelper.WriteLogToFile($"AutoUpdate | SHA256 校验通过（线路 {group.GroupName}）");
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | SHA256 校验过程异常: {ex.Message}", LogHelper.LogType.Error);
                return false;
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

                    using (var resp = await client.GetAsync(fileUrl, HttpCompletionOption.ResponseHeadersRead, token))
                    {
                        resp.EnsureSuccessStatusCode();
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
                                    if (totalSize > 0)
                                    {
                                        double percent = (double)downloaded / totalSize * 100;
                                        progressCallback?.Invoke(percent, $"单线程下载中: {percent:F1}%");
                                    }
                                    lastProgressUpdate = DateTime.UtcNow;
                                }
                            }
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
                try { if (File.Exists(destinationPath)) File.Delete(destinationPath); } catch { }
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
        /// 安装指定版本的更新包并启动新版本进程以完成替换，然后退出当前应用程序。
        /// </summary>
        /// <remarks>
        /// 该方法会临时将 App.IsUpdateInstalling 置为 true、尝试关闭进程保护（并在结束时还原）、在必要时备份当前设置、解压更新 ZIP、启动解压后的新可执行文件（以更新模式传递旧进程 ID、解压路径和目标路径等参数），并在新进程启动后关闭当前进程。方法会记录日志并在遇到错误时安全退出相应步骤，但不会抛出异常给调用方以外的上下文。</remarks>
        /// <param name="version">要安装的版本号，用于定位更新包文件名（与 <see cref="GetLocalUpdateZipFilePath"/> 一致；选择 x64 包时为 InkCanvasForClass.CE.{version}-x64.zip）。</param>
        /// <param name="isInSilence">指示是否以静默模式启动新版本（影响传递给新进程的参数和可能的用户提示）。</param>
        public static void InstallNewVersionApp(string version, bool isInSilence)
        {
            bool wasProcessProtectionEnabled = false;
            try
            {
                wasProcessProtectionEnabled = ProcessProtectionManager.Enabled;
            }
            catch
            {
            }

            try
            {
                App.IsUpdateInstalling = true;
                if (wasProcessProtectionEnabled)
                {
                    try { ProcessProtectionManager.SetEnabled(false); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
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

                string zipFilePath = GetLocalUpdateZipFilePath(version);
                LogHelper.WriteLogToFile($"AutoUpdate | 检查ZIP文件: {zipFilePath}");

                if (!File.Exists(zipFilePath))
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | ZIP文件未找到: {zipFilePath}", LogHelper.LogType.Error);
                    return;
                }

                FileInfo fileInfo = new FileInfo(zipFilePath);
                if (fileInfo.Length == 0)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | ZIP文件为空，无法继续", LogHelper.LogType.Error);
                    return;
                }
                LogHelper.WriteLogToFile($"AutoUpdate | ZIP文件大小: {fileInfo.Length} 字节");

                // 单文件发布时 AppContext.BaseDirectory 指向临时解压目录，需要用 ProcessPath 获取 exe 真实所在目录
                string currentAppDir = Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory;
                string appPath = Process.GetCurrentProcess().MainModule.FileName;
                int currentProcessId = Process.GetCurrentProcess().Id;

                LogHelper.WriteLogToFile($"AutoUpdate | 当前应用程序目录: {currentAppDir}");
                LogHelper.WriteLogToFile($"AutoUpdate | 当前进程ID: {currentProcessId}");
                LogHelper.WriteLogToFile($"AutoUpdate | 静默更新模式: {isInSilence}");

                // 创建解压目录
                string extractPath = Path.Combine(updatesFolderPath, $"Extract_{version}");
                if (Directory.Exists(extractPath))
                {
                    try
                    {
                        Directory.Delete(extractPath, true);
                        LogHelper.WriteLogToFile($"AutoUpdate | 清理已存在的解压目录: {extractPath}");
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"AutoUpdate | 清理解压目录失败: {ex.Message}", LogHelper.LogType.Warning);
                    }
                }

                try
                {
                    Directory.CreateDirectory(extractPath);
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建解压目录: {extractPath}");
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 创建解压目录失败: {ex.Message}", LogHelper.LogType.Error);
                    return;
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
                    return;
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
                    return;
                }

                // 启动新版本进程
                try
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 准备启动新版本进程: {newAppPath}");

                    // 启动新版本进程（以更新模式）
                    // 只在路径包含空格时才加引号，避免Windows命令行解析将引号后的参数吞入
                    string escExtract = extractPath.TrimEnd('\\').Contains(" ") ? $"\"{extractPath.TrimEnd('\\')}\"" : extractPath.TrimEnd('\\');
                    string escTarget = currentAppDir.TrimEnd('\\').Contains(" ") ? $"\"{currentAppDir.TrimEnd('\\')}\"" : currentAppDir.TrimEnd('\\');
                    string arguments = $"--update-mode --old-process-id={currentProcessId} --extract-path={escExtract} --target-path={escTarget} --is-silence={isInSilence}";

                    LogHelper.WriteLogToFile($"AutoUpdate | 启动新进程的命令行: {newAppPath} {arguments}");

                    ProcessStartInfo startInfo = new ProcessStartInfo
                    {
                        FileName = newAppPath,
                        Arguments = arguments,
                        UseShellExecute = false,
                        CreateNoWindow = false
                    };

                    Process updateProcess = Process.Start(startInfo);
                    LogHelper.WriteLogToFile("AutoUpdate | 新版本进程启动命令已执行");

                    // 只做短确认（~500ms）取代原来的固定 2 秒等待：
                    // 更新进程无窗口、启动后立即进入 PerformUpdate 等待旧进程退出，
                    // 旧进程无需为它留"就绪时间"。本方法运行在旧进程 UI 线程上，
                    // 固定睡眠会直接表现为"点退出/安装更新后界面卡住"。
                    if (updateProcess != null)
                    {
                        for (int i = 0; i < 5; i++)
                        {
                            if (updateProcess.HasExited)
                            {
                                LogHelper.WriteLogToFile($"AutoUpdate | 更新进程提前退出 (ExitCode={SafeGetExitCode(updateProcess)})，旧进程将直接退出", LogHelper.LogType.Warning);
                                break;
                            }
                            Thread.Sleep(100);
                        }
                        updateProcess.Dispose();
                    }

                    // 关闭当前旧软件进程
                    LogHelper.WriteLogToFile("AutoUpdate | 关闭当前旧软件进程");
                    App.IsAppExitByUser = true;
                    Application.Current.Dispatcher.Invoke(() =>
                    {
                        Application.Current.Shutdown();
                    });
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 启动新版本进程时出错: {ex.Message}", LogHelper.LogType.Error);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 准备更新安装时出错: {ex.Message}", LogHelper.LogType.Error);
                if (ex.InnerException != null)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 内部异常: {ex.InnerException.Message}", LogHelper.LogType.Error);
                }
            }
            finally
            {
                // 确保无论更新成功还是失败，都恢复标志位和进程保护状态
                App.IsUpdateInstalling = false;
                try
                {
                    ProcessProtectionManager.SetEnabled(wasProcessProtectionEnabled);
                }
                catch
                {
                }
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
                                await PerformUpdate(oldProcessId, extractPath, targetPath, isSilence);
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
        private static async Task PerformUpdate(int oldProcessId, string extractPath, string targetPath, bool isSilence)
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
                    if (copySuccess && !VerifyInstalledBridgePayload(extractPath, targetPath))
                    {
                        LogHelper.WriteLogToFile(
                            "AutoUpdate | 安装后文件校验失败，重新覆盖核心文件",
                            LogHelper.LogType.Warning);
                        copySuccess = await CopyDirectoryWithRetryAsync(extractPath, targetPath);
                    }

                    if (copySuccess && !VerifyInstalledBridgePayload(extractPath, targetPath))
                    {
                        LogHelper.WriteLogToFile(
                            "AutoUpdate | 安装后核心文件仍不一致，取消启动新版本以避免混合运行时",
                            LogHelper.LogType.Error);
                        copySuccess = false;
                    }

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

                // 清理临时文件
                try
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 清理临时文件");

                    // 删除解压目录
                    if (Directory.Exists(extractPath))
                    {
                        Directory.Delete(extractPath, true);
                        LogHelper.WriteLogToFile($"AutoUpdate | 删除解压目录: {extractPath}");
                    }

                    // 删除ZIP文件
                    string zipFile = Path.Combine(updatesFolderPath, "InkCanvasForClass.CE.*.zip");
                    string[] zipFiles = Directory.GetFiles(updatesFolderPath, "InkCanvasForClass.CE.*.zip");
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

        private static bool VerifyInstalledBridgePayload(string sourceDir, string destinationDir)
        {
            foreach (string fileName in UpdateFilesToOverwrite)
            {
                string sourcePath = Path.Combine(sourceDir, fileName);
                if (!File.Exists(sourcePath)) continue;

                string destinationPath = Path.Combine(destinationDir, fileName);
                if (!File.Exists(destinationPath))
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 安装校验缺少文件: {fileName}",
                        LogHelper.LogType.Error);
                    return false;
                }

                try
                {
                    var sourceInfo = new FileInfo(sourcePath);
                    var destinationInfo = new FileInfo(destinationPath);
                    if (sourceInfo.Length != destinationInfo.Length ||
                        !string.Equals(
                            ComputeFileSha256(sourcePath),
                            ComputeFileSha256(destinationPath),
                            StringComparison.OrdinalIgnoreCase))
                    {
                        LogHelper.WriteLogToFile(
                            $"AutoUpdate | 安装校验不一致: {fileName}",
                            LogHelper.LogType.Error);
                        return false;
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"AutoUpdate | 安装校验读取 {fileName} 失败: {ex.Message}",
                        LogHelper.LogType.Error);
                    return false;
                }
            }

            return true;
        }

        private static string ComputeFileSha256(string path)
        {
            using var sha256 = SHA256.Create();
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return Convert.ToHexString(sha256.ComputeHash(stream));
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
            try
            {
                if (Directory.Exists(updatesFolderPath))
                {
                    foreach (string file in Directory.GetFiles(updatesFolderPath, "*", SearchOption.AllDirectories))
                    {
                        try { File.Delete(file); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    }
                    foreach (string dir in Directory.GetDirectories(updatesFolderPath))
                    {
                        try { Directory.Delete(dir, true); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                    }
                    try { Directory.Delete(updatesFolderPath, true); } catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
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
                if (availableGroups.Count == 0)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 修复版本时无可用线路组", LogHelper.LogType.Error);
                    return false;
                }

                if (preferredGroup != null)
                {
                    availableGroups.RemoveAll(g => g.GroupName == preferredGroup.GroupName);
                    availableGroups.Insert(0, preferredGroup);
                    LogHelper.WriteLogToFile($"AutoUpdate | 修复版本下载优先使用线路组: {preferredGroup.GroupName}");
                }

                // 无论版本是否为最新，都下载远程版本
                bool downloadResult = await DownloadSetupFileWithFallback(remoteVersion, availableGroups);
                if (!downloadResult)
                {
                    LogHelper.WriteLogToFile("AutoUpdate | 修复版本时下载更新失败", LogHelper.LogType.Error);
                    return false;
                }

                // 执行安装，静默模式
                InstallNewVersionApp(remoteVersion, true);
                App.IsAppExitByUser = true;
                Application.Current.Dispatcher.Invoke(() =>
                {
                    Application.Current.Shutdown();
                });
                return true;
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
            try
            {
                channel = GetEffectiveUpdateChannel(channel);
                string apiUrl = GetGithubReleasesApiUrl(channel);
                using (var client = new HttpClient())
                {
                    client.DefaultRequestHeaders.Add("User-Agent", "ICC-CE Auto Updater");
                    LogHelper.WriteLogToFile("AutoUpdate | 使用GitHub API调用");
                    var response = await client.GetStringAsync(apiUrl);
                    var arr = JArray.Parse(response);
                    foreach (var item in arr)
                    {
                        if (!IsGithubReleaseEligibleForCurrentChannel(item, channel))
                            continue;

                        string version = item["tag_name"]?.ToString();
                        string releaseNotes = item["body"]?.ToString();
                        string downloadUrl = PickBrowserDownloadUrlFromRelease(item);
                        if (!string.IsNullOrEmpty(version) && !string.IsNullOrEmpty(downloadUrl))
                            result.Add((version, downloadUrl, releaseNotes));
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | 获取历史版本失败: {ex.Message}", LogHelper.LogType.Error);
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
                var testUrl = $"https://github.com/InkCanvasForClass/community/raw/refs/heads/{GetUpdateBranch()}/AutomaticUpdateVersionControl.txt";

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
        public static async Task<bool> StartManualDownloadAndInstall(string version, UpdateChannel channel, Action<double, string> progressCallback = null)
        {
            try
            {
                // 先检测并排序所有可用线路组
                var groups = await GetAvailableLineGroupsOrdered(channel);
                bool downloadSuccess = await DownloadSetupFileWithFallback(version, groups, progressCallback);
                if (!downloadSuccess)
                {
                    LogHelper.WriteLogToFile($"AutoUpdate | 手动下载版本{version}失败");
                    return false;
                }
                LogHelper.WriteLogToFile($"AutoUpdate | 手动安装版本: {version}");
                InstallNewVersionApp(version, true);
                App.IsAppExitByUser = true;
                Application.Current.Dispatcher.Invoke(() =>
                {
                    Application.Current.Shutdown();
                });
                return true;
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
