using System;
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

namespace InkCanvas.Launcher
{
    internal static partial class Program
    {
        private const string RuntimeDownloadVersion = "10.0.16";
        private const string RuntimeDownloadSdkVersion = "10.0.405";
        private const string RuntimeDownloadTempFolderName = "InkCanvasForClass";
        private const int SdkEntryDownloadConcurrency = 4;
        private const long MaxRemoteCentralDirectoryBytes = 16L * 1024 * 1024;
        private const uint ProgressDialogNormal = 0x00000000;
        private const uint ProgressDialogAutoTime = 0x00000002;
        private const uint ProgressDialogNoMinimize = 0x00000008;
        private const uint ClsctxInprocServer = 0x00000001;

        private static readonly string[] OfficialDotnetDownloadBases =
        {
            "https://builds.dotnet.microsoft.com/dotnet",
            "https://dotnetcli.azureedge.net/dotnet"
        };

        private static readonly IReadOnlyDictionary<string, string> DesktopRuntimeZipSha512ByArch =
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["x64"] = "081637c3a6da892d79d44b7590bbfb5d773788999b91b56dc3a944bc292f5c52a158861b3d71f685037702604aec89e48b2d938407d44b582eb80513de361a76",
                ["x86"] = "5078e7aa24c99e8d4f22e7ffc0c5d17aa161d2412b2e0fb50ce0154389898a211d05d977561dc851ca3d74abe2a711022aad154a4779b79ee3a53f3cac4cff59",
                ["arm64"] = "c0981b394dc9390499932ec693f663fa0862455f6d0c0ef4674e1d2343a5ba0910cd51a69cceb49777b30aad31ff841b79f25e8cf51643cc100ad6ad12dad67e"
            };

        private static readonly IReadOnlyDictionary<string, RuntimeInstallerInfo> RuntimeInstallersByArch =
            new Dictionary<string, RuntimeInstallerInfo>(StringComparer.OrdinalIgnoreCase)
            {
                ["x64"] = new RuntimeInstallerInfo
                {
                    FileName = "windowsdesktop-runtime-10.0.16-win-x64.exe",
                    Size = 60025416,
                    Sha256 = "cb64d47d25e65b95d9a33acacabc8742bf432db2cc687e0642765566fc3a3fd3",
                    DownloadMicrosoftUrl = "https://download.microsoft.com/download/91e2a7be-db21-4df0-be3e-56aa8b96af02/5fe82fec-2fb4-4a85-871a-859550d33f4c/windowsdesktop-runtime-10.0.16-win-x64.exe"
                },
                ["x86"] = new RuntimeInstallerInfo
                {
                    FileName = "windowsdesktop-runtime-10.0.16-win-x86.exe",
                    Size = 55595352,
                    Sha256 = "4c2f5f103cabe571433fd5dea6e8bea2bb7a9128580d4f379cd1cbe5c4e7c1a6",
                    DownloadMicrosoftUrl = "https://download.microsoft.com/download/91e2a7be-db21-4df0-be3e-56aa8b96af02/d49dfee0-7254-46d2-b187-d2a3680c256e/windowsdesktop-runtime-10.0.16-win-x86.exe"
                },
                ["arm64"] = new RuntimeInstallerInfo
                {
                    FileName = "windowsdesktop-runtime-10.0.16-win-arm64.exe",
                    Size = 54055224,
                    Sha256 = "cae8e21887118a85a315b8138e5d98dbad261b8586c264a90ffd9a4a718d0b17",
                    DownloadMicrosoftUrl = "https://download.microsoft.com/download/91e2a7be-db21-4df0-be3e-56aa8b96af02/9557d9f6-56e0-4b68-bc74-b448cba3f1f0/windowsdesktop-runtime-10.0.16-win-arm64.exe"
                }
            };

        private sealed class RuntimeInstallerInfo
        {
            public string FileName { get; set; }
            public long Size { get; set; }
            public string Sha256 { get; set; }
            public string DownloadMicrosoftUrl { get; set; }
        }

        private sealed class RuntimeDownloadResult
        {
            public string TempRoot { get; set; }
            public string StagingDirectory { get; set; }
        }

        private sealed class RemoteZipEntry
        {
            public string Name { get; set; }
            public ushort CompressionMethod { get; set; }
            public uint Crc32 { get; set; }
            public long CompressedSize { get; set; }
            public long UncompressedSize { get; set; }
            public long LocalHeaderOffset { get; set; }
            public ushort FileNameLength { get; set; }
            public ushort ExtraLength { get; set; }
        }

        private sealed class RemoteZipIndex
        {
            public long ArchiveSize { get; set; }
            public List<RemoteZipEntry> Entries { get; set; }
            public string[] SourceUrls { get; set; }
        }

        private sealed class RuntimeProgressState
        {
            private readonly object _gate = new object();
            private ulong _completed;
            private ulong _total = 1;
            private string _line1 = "正在准备下载 .NET 10 Runtime...";
            private string _line2 = "";

            public void SetTotal(ulong total)
            {
                lock (_gate)
                {
                    _total = Math.Max(1UL, total);
                    if (_completed > _total)
                        _completed = _total;
                }
            }

            public void AddCompleted(ulong bytes)
            {
                if (bytes == 0) return;
                lock (_gate)
                {
                    _completed = Math.Min(_total, _completed + bytes);
                }
            }

            public void AdvancePhase(string line1, string line2)
            {
                lock (_gate)
                {
                    _line1 = line1 ?? "";
                    _line2 = line2 ?? "";
                }
            }

            public void Snapshot(out ulong completed, out ulong total, out string line1, out string line2)
            {
                lock (_gate)
                {
                    completed = _completed;
                    total = _total;
                    line1 = _line1;
                    line2 = _line2;
                }
            }
        }

        private sealed class SystemProgressDialog : IDisposable
        {
            private static readonly Guid ClsidProgressDialog =
                new Guid("F8383852-FCD3-11D1-A6B9-006097DF5BD4");
            private static readonly Guid IidProgressDialog =
                new Guid("EBBC7C04-315E-11D2-B62F-006097DF5BD4");

            private IntPtr _instance;
            private bool _started;
            private bool _disabled;
            private string _lastLine1;
            private string _lastLine2;
            private ulong _lastCompleted;
            private ulong _lastTotal;

            private SystemProgressDialog(IntPtr instance)
            {
                _instance = instance;
            }

            public static SystemProgressDialog TryCreate()
            {
                try
                {
                    Guid clsid = ClsidProgressDialog;
                    Guid iid = IidProgressDialog;
                    int hr = CoCreateInstance(
                        ref clsid,
                        IntPtr.Zero,
                        ClsctxInprocServer,
                        ref iid,
                        out IntPtr instance);
                    if (hr < 0 || instance == IntPtr.Zero)
                        return null;
                    return new SystemProgressDialog(instance);
                }
                catch
                {
                    return null;
                }
            }

            public void Start(string title)
            {
                try
                {
                    ThrowIfFailed(ProgressDialogStart(
                        _instance,
                        IntPtr.Zero,
                        IntPtr.Zero,
                        ProgressDialogNormal | ProgressDialogAutoTime | ProgressDialogNoMinimize,
                        IntPtr.Zero));
                    _started = true;
                    ThrowIfFailed(ProgressDialogSetTitle(_instance, title));
                    ThrowIfFailed(ProgressDialogSetCancelMessage(_instance, "正在取消..."));
                    ThrowIfFailed(ProgressDialogSetLineText(_instance, 1, "正在准备下载 .NET 10 Runtime...", false));
                    ThrowIfFailed(ProgressDialogSetLineText(_instance, 2, "", true));
                    ThrowIfFailed(ProgressDialogSetProgress64(_instance, 0, 1));
                }
                catch
                {
                    _disabled = true;
                }
            }

            public bool IsCancellationRequested()
            {
                if (_disabled || !_started) return false;
                try
                {
                    return ProgressDialogHasUserCancelled(_instance) != 0;
                }
                catch
                {
                    _disabled = true;
                    return false;
                }
            }

            public void Apply(RuntimeProgressState state)
            {
                if (_disabled || !_started) return;
                try
                {
                    state.Snapshot(out ulong completed, out ulong total, out string line1, out string line2);
                    if (total != _lastTotal || completed != _lastCompleted)
                    {
                        ThrowIfFailed(ProgressDialogSetProgress64(_instance, completed, total));
                        _lastCompleted = completed;
                        _lastTotal = total;
                    }
                    if (!string.Equals(line1, _lastLine1, StringComparison.Ordinal))
                    {
                        ThrowIfFailed(ProgressDialogSetLineText(_instance, 1, line1, false));
                        _lastLine1 = line1;
                    }
                    if (!string.Equals(line2, _lastLine2, StringComparison.Ordinal))
                    {
                        ThrowIfFailed(ProgressDialogSetLineText(_instance, 2, line2, true));
                        _lastLine2 = line2;
                    }
                }
                catch
                {
                    _disabled = true;
                }
            }

            public void Dispose()
            {
                if (_instance == IntPtr.Zero) return;
                if (_started)
                {
                    try { ProgressDialogStop(_instance); } catch { }
                    _started = false;
                }
                try
                {
                    ProgressDialogRelease(_instance);
                }
                catch
                {
                }
                _instance = IntPtr.Zero;
            }
        }

        private static RuntimeDownloadResult InstallRuntimeWithOfficialInstaller(
            string rid,
            string architecture)
        {
            if (!RuntimeInstallersByArch.TryGetValue(architecture, out RuntimeInstallerInfo info))
                throw new PlatformNotSupportedException("不支持的 runtime 安装器架构: " + architecture);

            string tempRoot = Path.Combine(
                Path.GetTempPath(),
                RuntimeDownloadTempFolderName,
                "runtime-installer-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            string installerPath = Path.Combine(tempRoot, info.FileName);
            string stagingDirectory = Path.Combine(tempRoot, "runtime");
            string[] urls =
            {
                info.DownloadMicrosoftUrl,
                $"https://builds.dotnet.microsoft.com/dotnet/WindowsDesktop/{RuntimeDownloadVersion}/{info.FileName}"
            };

            try
            {
                RunWithSystemProgressDialog(
                    "InkCanvasForClass - 下载 .NET 10 Runtime 安装器",
                    async (progress, cancellationToken) =>
                    {
                        progress.SetTotal((ulong)info.Size);
                        progress.AdvancePhase("正在下载官方 .NET 10 Runtime 安装器...", info.FileName);
                        await DownloadRuntimeFileWithFallbackAsync(
                            urls,
                            installerPath,
                            info.Size,
                            info.Sha256,
                            useSha512: false,
                            progress,
                            cancellationToken).ConfigureAwait(false);
                        return true;
                    });

                RunRuntimeInstallerSilently(installerPath);
                CopyInstalledRuntimeToStaging(stagingDirectory);
                ValidateDownloadedRuntime(stagingDirectory);
                return new RuntimeDownloadResult
                {
                    TempRoot = tempRoot,
                    StagingDirectory = stagingDirectory
                };
            }
            catch
            {
                TryDeleteDirectory(tempRoot);
                throw;
            }
        }

        private static void RunRuntimeInstallerSilently(string installerPath)
        {
            try
            {
                var startInfo = new ProcessStartInfo(installerPath)
                {
                    Arguments = "/install /quiet /norestart",
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using Process process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("无法启动 .NET Runtime 安装器");
                if (!process.WaitForExit(600000))
                {
                    try { process.Kill(entireProcessTree: true); } catch { }
                    throw new TimeoutException("等待 .NET Runtime 安装器超时");
                }

                int exitCode = process.ExitCode;
                if (exitCode != 0 && exitCode != 3010 && exitCode != 1641)
                    throw new InvalidOperationException($"官方 Runtime 安装器失败（ExitCode={exitCode}）");
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("已取消 UAC 授权", ex);
            }
        }

        private static void CopyInstalledRuntimeToStaging(string stagingDirectory)
        {
            if (!TryFindGlobalRuntimeRoot(out string globalRoot, out InstalledRuntimeLayout layout) ||
                layout == null ||
                layout.DesktopVersion == null ||
                layout.DesktopVersion.Major != 10)
            {
                throw new InvalidOperationException("安装器执行完成，但未找到对应架构的 .NET 10 Runtime");
            }

            string dotnetExe = Path.Combine(globalRoot, "dotnet.exe");
            string fxrDirectory = Path.Combine(globalRoot, "host", "fxr", layout.FxrVersionName);
            string netCoreDirectory = Path.Combine(
                globalRoot, "shared", "Microsoft.NETCore.App", layout.NetCoreVersionName);
            string windowsDesktopDirectory = Path.Combine(
                globalRoot, "shared", "Microsoft.WindowsDesktop.App", layout.DesktopVersionName);
            string licensePath = Path.Combine(globalRoot, "LICENSE.txt");
            string noticesPath = Path.Combine(globalRoot, "ThirdPartyNotices.txt");
            if (!File.Exists(dotnetExe) ||
                !Directory.Exists(fxrDirectory) ||
                !Directory.Exists(netCoreDirectory) ||
                !Directory.Exists(windowsDesktopDirectory) ||
                !File.Exists(licensePath) ||
                !File.Exists(noticesPath))
            {
                throw new InvalidOperationException("系统安装目录中缺少完整的 .NET 10 Runtime 文件");
            }

            Directory.CreateDirectory(stagingDirectory);
            File.Copy(dotnetExe, Path.Combine(stagingDirectory, "dotnet.exe"), overwrite: true);
            File.Copy(licensePath, Path.Combine(stagingDirectory, "LICENSE.txt"), overwrite: true);
            File.Copy(noticesPath, Path.Combine(stagingDirectory, "ThirdPartyNotices.txt"), overwrite: true);
            CopyDirectory(
                fxrDirectory,
                Path.Combine(stagingDirectory, "host", "fxr", layout.FxrVersionName));
            CopyDirectory(
                netCoreDirectory,
                Path.Combine(stagingDirectory, "shared", "Microsoft.NETCore.App", layout.NetCoreVersionName));
            CopyDirectory(
                windowsDesktopDirectory,
                Path.Combine(stagingDirectory, "shared", "Microsoft.WindowsDesktop.App", layout.DesktopVersionName));
        }

        private static RuntimeDownloadResult DownloadRuntimeWithProgress(string rid, string architecture)
        {
            if (string.IsNullOrWhiteSpace(rid) || string.IsNullOrWhiteSpace(architecture))
                throw new ArgumentException("缺少 runtime 下载架构信息");
            if (!DesktopRuntimeZipSha512ByArch.ContainsKey(architecture))
                throw new PlatformNotSupportedException("不支持的 runtime 架构: " + architecture);

            string tempRoot = Path.Combine(
                Path.GetTempPath(),
                RuntimeDownloadTempFolderName,
                "runtime-download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempRoot);
            string stagingDirectory = Path.Combine(tempRoot, "runtime");

            try
            {
                return RunWithSystemProgressDialog(
                    "InkCanvasForClass - 下载 .NET 10 Runtime",
                    (progress, cancellationToken) => DownloadRuntimeCoreAsync(
                        tempRoot,
                        stagingDirectory,
                        rid,
                        architecture,
                        progress,
                        cancellationToken));
            }
            catch
            {
                TryDeleteDirectory(tempRoot);
                throw;
            }
        }

        private static T RunWithSystemProgressDialog<T>(
            string title,
            Func<RuntimeProgressState, CancellationToken, Task<T>> work)
        {
            var state = new RuntimeProgressState();
            using var cancellation = new CancellationTokenSource();
            using SystemProgressDialog dialog = SystemProgressDialog.TryCreate();
            if (dialog == null)
                return work(state, cancellation.Token).GetAwaiter().GetResult();

            dialog.Start(title);
            Task<T> task = Task.Run(() => work(state, cancellation.Token));
            bool cancellationRequested = false;
            try
            {
                while (!task.IsCompleted)
                {
                    PumpNativeMessages();
                    if (!cancellationRequested && dialog.IsCancellationRequested())
                    {
                        cancellationRequested = true;
                        cancellation.Cancel();
                        state.AdvancePhase("正在取消...", "");
                    }
                    dialog.Apply(state);
                    Thread.Sleep(15);
                }

                PumpNativeMessages();
                dialog.Apply(state);
                if (task.IsCanceled)
                    throw new OperationCanceledException(cancellation.Token);
                return task.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                try { cancellation.Cancel(); } catch { }
                throw;
            }
            finally
            {
                dialog.Dispose();
            }
        }

        private static async Task<RuntimeDownloadResult> DownloadRuntimeCoreAsync(
            string tempRoot,
            string stagingDirectory,
            string rid,
            string architecture,
            RuntimeProgressState progress,
            CancellationToken cancellationToken)
        {
            string desktopRuntimeName = $"windowsdesktop-runtime-{RuntimeDownloadVersion}-win-{architecture}.zip";
            string sdkName = $"dotnet-sdk-{RuntimeDownloadSdkVersion}-win-{architecture}.zip";
            string[] desktopRuntimeUrls = OfficialDotnetDownloadBases
                .Select(b => $"{b}/WindowsDesktop/{RuntimeDownloadVersion}/{desktopRuntimeName}")
                .ToArray();
            string[] sdkUrls = OfficialDotnetDownloadBases
                .Select(b => $"{b}/Sdk/{RuntimeDownloadSdkVersion}/{sdkName}")
                .ToArray();

            Directory.CreateDirectory(stagingDirectory);
            bool useSystemProxy = false;
            RemoteZipIndex desktopIndex;
            RemoteZipIndex sdkIndex;
            progress.AdvancePhase("正在分析 .NET 10 Runtime...", "读取微软官方 ZIP 目录");
            try
            {
                using HttpClient directClient = CreateRuntimeHttpClient(useProxy: false);
                (desktopIndex, sdkIndex) = await ReadBothRemoteZipIndexesAsync(
                    directClient,
                    desktopRuntimeUrls,
                    sdkUrls,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 直连失败时回退系统代理，兼容必须经校园/企业代理访问外网的环境。
                useSystemProxy = true;
                using HttpClient proxyClient = CreateRuntimeHttpClient(useProxy: true);
                (desktopIndex, sdkIndex) = await ReadBothRemoteZipIndexesAsync(
                    proxyClient,
                    desktopRuntimeUrls,
                    sdkUrls,
                    cancellationToken).ConfigureAwait(false);
            }

            using HttpClient client = CreateRuntimeHttpClient(useProxy: useSystemProxy);

            var desktopEntryNames = new HashSet<string>(
                desktopIndex.Entries.Select(e => NormalizeZipPath(e.Name)),
                StringComparer.OrdinalIgnoreCase);
            List<RemoteZipEntry> missingEntries = sdkIndex.Entries
                .Where(entry => IsRequiredRuntimeEntry(entry.Name))
                .Where(entry => !desktopEntryNames.Contains(NormalizeZipPath(entry.Name)))
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (missingEntries.Count == 0)
                throw new InvalidDataException("SDK ZIP 中没有找到可补齐的 .NET 10 Runtime 文件");
            if (missingEntries.Any(entry => entry.CompressionMethod != 0 && entry.CompressionMethod != 8))
                throw new InvalidDataException("SDK ZIP 使用了不支持的压缩方式");

            ulong missingDownloadBytes = 0;
            foreach (RemoteZipEntry entry in missingEntries)
            {
                missingDownloadBytes += checked((ulong)(
                    30L + entry.FileNameLength + entry.ExtraLength + entry.CompressedSize));
            }
            ulong totalDownloadBytes = checked((ulong)desktopIndex.ArchiveSize + missingDownloadBytes);
            if (totalDownloadBytes > MaxRuntimeArchiveBytes)
                throw new InvalidDataException("runtime 下载体积超过限制");
            progress.SetTotal(totalDownloadBytes);

            string desktopRuntimeZipPath = Path.Combine(tempRoot, desktopRuntimeName);
            progress.AdvancePhase("正在下载 .NET 10 Desktop Runtime...", desktopRuntimeName);
            await DownloadRuntimeFileWithFallbackAsync(
                desktopRuntimeUrls,
                desktopRuntimeZipPath,
                desktopIndex.ArchiveSize,
                DesktopRuntimeZipSha512ByArch[architecture],
                useSha512: true,
                progress,
                cancellationToken,
                preferSystemProxy: useSystemProxy).ConfigureAwait(false);

            progress.AdvancePhase("正在解压 Desktop Runtime...", desktopRuntimeName);
            ExtractRuntimeZip(desktopRuntimeZipPath, stagingDirectory);

            progress.AdvancePhase(
                "正在从 SDK ZIP 补齐缺失文件...",
                $"缺少 {missingEntries.Count} 个文件");
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                Exception firstDownloadError = null;
                var downloadErrorGate = new object();
                var options = new ParallelOptions
                {
                    MaxDegreeOfParallelism = SdkEntryDownloadConcurrency,
                    CancellationToken = linked.Token
                };
                try
                {
                    await Parallel.ForEachAsync(
                        missingEntries,
                        options,
                        async (entry, token) =>
                        {
                            try
                            {
                                string destination = ResolveSafeArchivePath(stagingDirectory, entry.Name);
                                await DownloadRemoteZipEntryAsync(
                                    client,
                                    sdkIndex,
                                    entry,
                                    destination,
                                    progress,
                                    token).ConfigureAwait(false);
                            }
                            catch (Exception ex)
                            {
                                lock (downloadErrorGate)
                                {
                                    firstDownloadError ??= ex;
                                }
                                linked.Cancel();
                                throw;
                            }
                        }).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    if (firstDownloadError != null)
                        throw new IOException("从 SDK ZIP 补齐 runtime 文件失败", firstDownloadError);
                    throw new InvalidDataException("从 SDK ZIP 补齐 runtime 文件失败或已取消");
                }
            }

            progress.AdvancePhase("正在校验 .NET 10 Runtime...", "");
            ValidateDownloadedRuntime(stagingDirectory);
            return new RuntimeDownloadResult
            {
                TempRoot = tempRoot,
                StagingDirectory = stagingDirectory
            };
        }

        private static void ValidateDownloadedRuntime(string stagingDirectory)
        {
            if (!TryFindInstalledRuntimeLayout(stagingDirectory, out InstalledRuntimeLayout layout) ||
                layout == null ||
                layout.DesktopVersion.Major != 10)
            {
                throw new InvalidDataException("下载的 runtime 不完整，缺少 .NET 10 运行时组件或架构不匹配");
            }

            if (!File.Exists(Path.Combine(stagingDirectory, "dotnet.exe")))
                throw new InvalidDataException("下载的 runtime 缺少 dotnet.exe");
            if (!File.Exists(Path.Combine(stagingDirectory, "LICENSE.txt")) ||
                !File.Exists(Path.Combine(stagingDirectory, "ThirdPartyNotices.txt")))
            {
                throw new InvalidDataException("下载的 runtime 缺少许可证或第三方声明文件");
            }
        }

        private static bool IsRequiredRuntimeEntry(string name)
        {
            string normalized = NormalizeZipPath(name);
            if (string.IsNullOrEmpty(normalized) || normalized.EndsWith("/", StringComparison.Ordinal))
                return false;
            return string.Equals(normalized, "dotnet.exe", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "LICENSE.txt", StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(normalized, "ThirdPartyNotices.txt", StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith($"host/fxr/{RuntimeDownloadVersion}/", StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith($"shared/Microsoft.NETCore.App/{RuntimeDownloadVersion}/", StringComparison.OrdinalIgnoreCase) ||
                   normalized.StartsWith($"shared/Microsoft.WindowsDesktop.App/{RuntimeDownloadVersion}/", StringComparison.OrdinalIgnoreCase);
        }

        private static string NormalizeZipPath(string path)
        {
            return (path ?? "").Replace('\\', '/').TrimStart('/');
        }

        private static HttpClient CreateRuntimeHttpClient(bool useProxy = false)
        {
            var handler = new SocketsHttpHandler
            {
                AutomaticDecompression = DecompressionMethods.None,
                AllowAutoRedirect = true,
                ConnectTimeout = TimeSpan.FromSeconds(20),
                UseProxy = useProxy
            };
            var client = new HttpClient(handler)
            {
                Timeout = Timeout.InfiniteTimeSpan
            };
            client.DefaultRequestHeaders.UserAgent.ParseAdd("InkCanvasForClass-Launcher/1.0");
            return client;
        }

        private static async Task<(RemoteZipIndex Desktop, RemoteZipIndex Sdk)> ReadBothRemoteZipIndexesAsync(
            HttpClient client,
            string[] desktopRuntimeUrls,
            string[] sdkUrls,
            CancellationToken cancellationToken)
        {
            Task<RemoteZipIndex> desktopIndexTask = ReadRemoteZipIndexAsync(
                client,
                desktopRuntimeUrls,
                cancellationToken);
            Task<RemoteZipIndex> sdkIndexTask = ReadRemoteZipIndexAsync(
                client,
                sdkUrls,
                cancellationToken);
            RemoteZipIndex[] indexes = await Task.WhenAll(desktopIndexTask, sdkIndexTask).ConfigureAwait(false);
            return (indexes[0], indexes[1]);
        }

        private static async Task<RemoteZipIndex> ReadRemoteZipIndexAsync(
            HttpClient client,
            string[] urls,
            CancellationToken cancellationToken)
        {
            var errors = new List<string>();
            foreach (string url in urls)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    RemoteZipIndex index = await ReadRemoteZipIndexFromSourceAsync(
                        client,
                        url,
                        cancellationToken).ConfigureAwait(false);
                    index.SourceUrls = new[] { url }
                        .Concat(urls.Where(candidate => !string.Equals(candidate, url, StringComparison.OrdinalIgnoreCase)))
                        .ToArray();
                    return index;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{url}: {ex.Message}");
                }
            }
            throw new IOException("无法读取微软官方 ZIP 目录：\r\n" + string.Join("\r\n", errors));
        }

        private static async Task<RemoteZipIndex> ReadRemoteZipIndexFromSourceAsync(
            HttpClient client,
            string url,
            CancellationToken cancellationToken)
        {
            RangeReadResult probe = await ReadRangeAsync(
                client,
                url,
                0,
                0,
                TimeSpan.FromSeconds(30),
                null,
                cancellationToken).ConfigureAwait(false);
            long archiveSize = probe.TotalLength;
            if (archiveSize <= 22 || archiveSize > int.MaxValue)
                throw new InvalidDataException("ZIP 大小不在支持范围内");

            int tailLength = checked((int)Math.Min(131072L, archiveSize));
            RangeReadResult tail = await ReadRangeAsync(
                client,
                url,
                archiveSize - tailLength,
                archiveSize - 1,
                TimeSpan.FromSeconds(30),
                null,
                cancellationToken).ConfigureAwait(false);
            if (!TryFindEndOfCentralDirectory(tail.Data, out int eocdOffset))
                throw new InvalidDataException("ZIP 缺少 EOCD 记录");

            byte[] tailBytes = tail.Data;
            int diskNumber = BitConverter.ToUInt16(tailBytes, eocdOffset + 4);
            int centralDirectoryDisk = BitConverter.ToUInt16(tailBytes, eocdOffset + 6);
            int entriesOnDisk = BitConverter.ToUInt16(tailBytes, eocdOffset + 8);
            int totalEntries = BitConverter.ToUInt16(tailBytes, eocdOffset + 10);
            uint centralDirectorySize = BitConverter.ToUInt32(tailBytes, eocdOffset + 12);
            uint centralDirectoryOffset = BitConverter.ToUInt32(tailBytes, eocdOffset + 16);
            if (diskNumber != 0 || centralDirectoryDisk != 0 || entriesOnDisk != totalEntries)
                throw new InvalidDataException("不支持分卷 ZIP");
            if (totalEntries == 0xFFFF ||
                centralDirectorySize == 0xFFFFFFFF ||
                centralDirectoryOffset == 0xFFFFFFFF)
            {
                throw new InvalidDataException("不支持 ZIP64 目录");
            }
            if (totalEntries == 0 ||
                centralDirectorySize == 0 ||
                centralDirectorySize > MaxRemoteCentralDirectoryBytes ||
                (long)centralDirectoryOffset + centralDirectorySize > archiveSize)
            {
                throw new InvalidDataException("ZIP 中央目录无效");
            }

            RangeReadResult centralDirectory = await ReadRangeAsync(
                client,
                url,
                centralDirectoryOffset,
                (long)centralDirectoryOffset + centralDirectorySize - 1,
                TimeSpan.FromSeconds(45),
                null,
                cancellationToken).ConfigureAwait(false);

            var entries = new List<RemoteZipEntry>(totalEntries);
            byte[] data = centralDirectory.Data;
            int position = 0;
            for (int i = 0; i < totalEntries; i++)
            {
                if (position + 46 > data.Length ||
                    BitConverter.ToUInt32(data, position) != 0x02014B50)
                {
                    throw new InvalidDataException("ZIP 中央目录条目损坏");
                }

                ushort flags = BitConverter.ToUInt16(data, position + 8);
                if ((flags & 1) != 0)
                    throw new InvalidDataException("ZIP 包含加密条目");
                ushort method = BitConverter.ToUInt16(data, position + 10);
                uint crc32 = BitConverter.ToUInt32(data, position + 16);
                uint compressedSize = BitConverter.ToUInt32(data, position + 20);
                uint uncompressedSize = BitConverter.ToUInt32(data, position + 24);
                ushort fileNameLength = BitConverter.ToUInt16(data, position + 28);
                ushort extraLength = BitConverter.ToUInt16(data, position + 30);
                ushort commentLength = BitConverter.ToUInt16(data, position + 32);
                uint localHeaderOffset = BitConverter.ToUInt32(data, position + 42);
                int next = position + 46 + fileNameLength + extraLength + commentLength;
                if (next > data.Length)
                    throw new InvalidDataException("ZIP 中央目录越界");
                if (compressedSize == 0xFFFFFFFF ||
                    uncompressedSize == 0xFFFFFFFF ||
                    localHeaderOffset == 0xFFFFFFFF)
                {
                    throw new InvalidDataException("不支持 ZIP64 条目");
                }

                string name = Encoding.UTF8.GetString(data, position + 46, fileNameLength);
                entries.Add(new RemoteZipEntry
                {
                    Name = NormalizeZipPath(name),
                    CompressionMethod = method,
                    Crc32 = crc32,
                    CompressedSize = compressedSize,
                    UncompressedSize = uncompressedSize,
                    LocalHeaderOffset = localHeaderOffset,
                    FileNameLength = fileNameLength,
                    ExtraLength = extraLength
                });
                position = next;
            }

            return new RemoteZipIndex
            {
                ArchiveSize = archiveSize,
                Entries = entries
            };
        }

        private static bool TryFindEndOfCentralDirectory(byte[] tail, out int offset)
        {
            offset = -1;
            for (int i = tail.Length - 22; i >= 0; i--)
            {
                if (BitConverter.ToUInt32(tail, i) == 0x06054B50)
                {
                    offset = i;
                    return true;
                }
            }
            return false;
        }

        private static async Task DownloadRuntimeFileWithFallbackAsync(
            string[] urls,
            string destinationPath,
            long expectedSize,
            string expectedHash,
            bool useSha512,
            RuntimeProgressState progress,
            CancellationToken cancellationToken,
            bool preferSystemProxy = false)
        {
            bool[] proxyModes = preferSystemProxy
                ? new[] { true, false }
                : new[] { false, true };
            var errors = new List<string>();
            foreach (bool useProxy in proxyModes)
            {
                using HttpClient client = CreateRuntimeHttpClient(useProxy);
                foreach (string url in urls)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    TryDeleteFile(destinationPath);
                    try
                    {
                        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                        timeout.CancelAfter(TimeSpan.FromMinutes(30));
                        using HttpResponseMessage response = await client.GetAsync(
                            url,
                            HttpCompletionOption.ResponseHeadersRead,
                            timeout.Token).ConfigureAwait(false);
                        response.EnsureSuccessStatusCode();
                        long? contentLength = response.Content.Headers.ContentLength;
                        if (contentLength.HasValue && contentLength.Value != expectedSize)
                            throw new InvalidDataException("Runtime 下载文件大小与微软官方清单不一致");

                        long total = 0;
                        using (Stream input = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false))
                        using (var output = new FileStream(
                            destinationPath,
                            FileMode.Create,
                            FileAccess.Write,
                            FileShare.None,
                            64 * 1024,
                            useAsync: true))
                        {
                            byte[] buffer = new byte[64 * 1024];
                            int read;
                            while ((read = await input.ReadAsync(buffer, 0, buffer.Length, timeout.Token).ConfigureAwait(false)) > 0)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                await output.WriteAsync(buffer, 0, read, timeout.Token).ConfigureAwait(false);
                                total += read;
                                progress.AddCompleted((ulong)read);
                            }
                            await output.FlushAsync(timeout.Token).ConfigureAwait(false);
                        }
                        if (total != expectedSize)
                            throw new InvalidDataException($"Runtime 下载文件大小不匹配: {total} != {expectedSize}");

                        string hash = await ComputeFileHashHexAsync(
                            destinationPath,
                            useSha512,
                            cancellationToken).ConfigureAwait(false);
                        if (!string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidDataException("Runtime 下载文件的哈希与微软官方清单不一致");
                        return;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        string modeLabel = useProxy ? "proxy" : "direct";
                        errors.Add($"{url} ({modeLabel}): {ex.Message}");
                        TryDeleteFile(destinationPath);
                    }
                }
            }
            throw new IOException("下载 Desktop Runtime 失败：\r\n" + string.Join("\r\n", errors));
        }

        private static async Task DownloadRemoteZipEntryAsync(
            HttpClient client,
            RemoteZipIndex index,
            RemoteZipEntry entry,
            string destinationPath,
            RuntimeProgressState progress,
            CancellationToken cancellationToken)
        {
            long estimatedLength = checked(
                30L + entry.FileNameLength + entry.ExtraLength + entry.CompressedSize);
            if (entry.LocalHeaderOffset < 0 ||
                entry.LocalHeaderOffset + estimatedLength > index.ArchiveSize)
            {
                throw new InvalidDataException("ZIP 条目偏移越界: " + entry.Name);
            }

            var errors = new List<string>();
            foreach (string sourceUrl in index.SourceUrls ?? Array.Empty<string>())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    RangeReadResult range = await ReadRangeAsync(
                        client,
                        sourceUrl,
                        entry.LocalHeaderOffset,
                        entry.LocalHeaderOffset + estimatedLength - 1,
                        TimeSpan.FromMinutes(5),
                        bytes => progress.AddCompleted((ulong)bytes),
                        cancellationToken).ConfigureAwait(false);
                    byte[] localHeader = range.Data;
                    if (localHeader.Length < 30 ||
                        BitConverter.ToUInt32(localHeader, 0) != 0x04034B50)
                    {
                        throw new InvalidDataException("ZIP 本地文件头损坏: " + entry.Name);
                    }

                    ushort localMethod = BitConverter.ToUInt16(localHeader, 8);
                    int localNameLength = BitConverter.ToUInt16(localHeader, 26);
                    int localExtraLength = BitConverter.ToUInt16(localHeader, 28);
                    if (localMethod != entry.CompressionMethod)
                        throw new InvalidDataException("ZIP 本地压缩方式不一致: " + entry.Name);

                    int fileNameOffset = 30;
                    if (fileNameOffset + localNameLength <= localHeader.Length)
                    {
                        string localName = Encoding.UTF8.GetString(localHeader, fileNameOffset, localNameLength);
                        if (!string.Equals(
                                NormalizeZipPath(localName),
                                NormalizeZipPath(entry.Name),
                                StringComparison.OrdinalIgnoreCase))
                        {
                            throw new InvalidDataException("ZIP 本地文件名不一致: " + entry.Name);
                        }
                    }

                    if (localNameLength != entry.FileNameLength ||
                        localExtraLength != entry.ExtraLength)
                    {
                        long dataStart = entry.LocalHeaderOffset + 30 + localNameLength + localExtraLength;
                        long dataEnd = checked(dataStart + entry.CompressedSize - 1);
                        if (dataEnd >= index.ArchiveSize)
                            throw new InvalidDataException("ZIP 本地条目越界: " + entry.Name);
                        RangeReadResult exactData = await ReadRangeAsync(
                            client,
                            sourceUrl,
                            dataStart,
                            dataEnd,
                            TimeSpan.FromMinutes(5),
                            null,
                            cancellationToken).ConfigureAwait(false);
                        WriteZipEntryToFile(exactData.Data, entry, destinationPath);
                        return;
                    }

                    int dataOffset = fileNameOffset + localNameLength + localExtraLength;
                    if (dataOffset + entry.CompressedSize > localHeader.Length)
                        throw new InvalidDataException("ZIP 压缩数据不完整: " + entry.Name);
                    byte[] compressedData = new byte[checked((int)entry.CompressedSize)];
                    Buffer.BlockCopy(localHeader, dataOffset, compressedData, 0, compressedData.Length);
                    WriteZipEntryToFile(compressedData, entry, destinationPath);
                    return;
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    errors.Add($"{sourceUrl}: {ex.Message}");
                }
            }

            throw new IOException(
                $"无法从微软官方 SDK ZIP 下载条目 {entry.Name}：\r\n{string.Join("\r\n", errors)}");
        }

        private static void WriteZipEntryToFile(
            byte[] compressedData,
            RemoteZipEntry entry,
            string destinationPath)
        {
            string parent = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
            string tempPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using var input = new MemoryStream(compressedData, writable: false);
                using Stream decoded = entry.CompressionMethod == 8
                    ? new DeflateStream(input, CompressionMode.Decompress, leaveOpen: false)
                    : input;
                using var output = new FileStream(
                    tempPath,
                    FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    64 * 1024);
                byte[] buffer = new byte[64 * 1024];
                uint crc = 0xFFFFFFFF;
                long total = 0;
                int read;
                while ((read = decoded.Read(buffer, 0, buffer.Length)) > 0)
                {
                    total += read;
                    if (total > entry.UncompressedSize)
                        throw new InvalidDataException("ZIP 条目解压后大小超过目录声明: " + entry.Name);
                    crc = UpdateCrc32(crc, buffer, 0, read);
                    output.Write(buffer, 0, read);
                }

                if (total != entry.UncompressedSize)
                    throw new InvalidDataException("ZIP 条目解压后大小不匹配: " + entry.Name);
                if ((crc ^ 0xFFFFFFFF) != entry.Crc32)
                    throw new InvalidDataException("ZIP 条目 CRC32 校验失败: " + entry.Name);
                output.Flush();
                output.Dispose();
                File.Move(tempPath, destinationPath, overwrite: true);
            }
            finally
            {
                TryDeleteFile(tempPath);
            }
        }

        private static async Task<RangeReadResult> ReadRangeAsync(
            HttpClient client,
            string url,
            long start,
            long end,
            TimeSpan timeout,
            Action<int> bytesRead,
            CancellationToken cancellationToken)
        {
            if (start < 0 || end < start)
                throw new ArgumentOutOfRangeException(nameof(start));
            long requestedLong = checked(end - start + 1);
            if (requestedLong <= 0 || requestedLong > int.MaxValue)
                throw new InvalidDataException("Range 请求大小无效");
            int requested = checked((int)requestedLong);

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeout);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Range = new RangeHeaderValue(start, end);
                using HttpResponseMessage response = await client.SendAsync(
                    request,
                    HttpCompletionOption.ResponseHeadersRead,
                    timeoutCts.Token).ConfigureAwait(false);
                if (response.StatusCode != HttpStatusCode.PartialContent)
                    throw new InvalidDataException($"服务器未返回 Range 响应（HTTP {(int)response.StatusCode}）");
                ContentRangeHeaderValue contentRange = response.Content.Headers.ContentRange;
                if (contentRange == null ||
                    contentRange.From != start ||
                    contentRange.To != end ||
                    !contentRange.Length.HasValue)
                {
                    throw new InvalidDataException("服务器 Content-Range 与请求不一致");
                }
                if (response.Content.Headers.ContentLength.HasValue &&
                    response.Content.Headers.ContentLength.Value != requested)
                {
                    throw new InvalidDataException("Range 响应长度不一致");
                }

                using Stream stream = await response.Content.ReadAsStreamAsync(timeoutCts.Token).ConfigureAwait(false);
                byte[] data = new byte[requested];
                int offset = 0;
                byte[] buffer = new byte[Math.Min(64 * 1024, Math.Max(1, requested))];
                while (offset < requested)
                {
                    int read = await stream.ReadAsync(
                        buffer,
                        0,
                        Math.Min(buffer.Length, requested - offset),
                        timeoutCts.Token).ConfigureAwait(false);
                    if (read <= 0)
                        throw new EndOfStreamException("Range 响应提前结束");
                    Buffer.BlockCopy(buffer, 0, data, offset, read);
                    offset += read;
                    bytesRead?.Invoke(read);
                }
                return new RangeReadResult(data, contentRange.Length.Value);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new TimeoutException("Range 请求超时");
            }
        }

        private sealed class RangeReadResult
        {
            public RangeReadResult(byte[] data, long totalLength)
            {
                Data = data;
                TotalLength = totalLength;
            }

            public byte[] Data { get; }
            public long TotalLength { get; }
        }

        private static async Task<string> ComputeFileHashHexAsync(
            string path,
            bool useSha512,
            CancellationToken cancellationToken)
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                64 * 1024,
                useAsync: true);
            using HashAlgorithm algorithm = useSha512
                ? (HashAlgorithm)SHA512.Create()
                : SHA256.Create();
            byte[] hash = await algorithm.ComputeHashAsync(stream, cancellationToken).ConfigureAwait(false);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        private static readonly uint[] Crc32Table = CreateCrc32Table();

        private static uint[] CreateCrc32Table()
        {
            var table = new uint[256];
            for (uint i = 0; i < table.Length; i++)
            {
                uint value = i;
                for (int bit = 0; bit < 8; bit++)
                    value = (value & 1) != 0 ? (0xEDB88320u ^ (value >> 1)) : (value >> 1);
                table[i] = value;
            }
            return table;
        }

        private static uint UpdateCrc32(uint crc, byte[] data, int offset, int count)
        {
            for (int i = 0; i < count; i++)
                crc = Crc32Table[(crc ^ data[offset + i]) & 0xFF] ^ (crc >> 8);
            return crc;
        }

        private static void ThrowIfFailed(int hr)
        {
            if (hr < 0) Marshal.ThrowExceptionForHR(hr);
        }

        private static unsafe int ProgressDialogStart(
            IntPtr instance,
            IntPtr hwndParent,
            IntPtr enableModeless,
            uint flags,
            IntPtr reserved)
        {
            void** vtable = *(void***)instance;
            var method = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, uint, IntPtr, int>)vtable[3];
            return method(instance, hwndParent, enableModeless, flags, reserved);
        }

        private static unsafe int ProgressDialogStop(IntPtr instance)
        {
            void** vtable = *(void***)instance;
            var method = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtable[4];
            return method(instance);
        }

        private static unsafe int ProgressDialogSetTitle(IntPtr instance, string title)
        {
            IntPtr text = Marshal.StringToHGlobalUni(title ?? "");
            try
            {
                void** vtable = *(void***)instance;
                var method = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)vtable[5];
                return method(instance, text);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        private static unsafe int ProgressDialogHasUserCancelled(IntPtr instance)
        {
            void** vtable = *(void***)instance;
            var method = (delegate* unmanaged[Stdcall]<IntPtr, int>)vtable[7];
            return method(instance);
        }

        private static unsafe int ProgressDialogSetProgress64(
            IntPtr instance,
            ulong completed,
            ulong total)
        {
            void** vtable = *(void***)instance;
            var method = (delegate* unmanaged[Stdcall]<IntPtr, ulong, ulong, int>)vtable[9];
            return method(instance, completed, total);
        }

        private static unsafe int ProgressDialogSetLineText(
            IntPtr instance,
            uint lineNumber,
            string text,
            bool compactPath)
        {
            IntPtr textPointer = Marshal.StringToHGlobalUni(text ?? "");
            try
            {
                void** vtable = *(void***)instance;
                var method = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int, IntPtr, int>)vtable[10];
                return method(instance, lineNumber, textPointer, compactPath ? 1 : 0, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(textPointer);
            }
        }

        private static unsafe int ProgressDialogSetCancelMessage(IntPtr instance, string message)
        {
            IntPtr text = Marshal.StringToHGlobalUni(message ?? "");
            try
            {
                void** vtable = *(void***)instance;
                var method = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, int>)vtable[11];
                return method(instance, text, IntPtr.Zero);
            }
            finally
            {
                Marshal.FreeHGlobal(text);
            }
        }

        private static unsafe void ProgressDialogRelease(IntPtr instance)
        {
            void** vtable = *(void***)instance;
            var method = (delegate* unmanaged[Stdcall]<IntPtr, uint>)vtable[2];
            method(instance);
        }

        private static void PumpNativeMessages()
        {
            while (PeekMessageW(out NativeMessage message, IntPtr.Zero, 0, 0, 1))
            {
                TranslateMessage(ref message);
                DispatchMessageW(ref message);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeMessage
        {
            public IntPtr hwnd;
            public uint message;
            public UIntPtr wParam;
            public IntPtr lParam;
            public uint time;
            public int pointX;
            public int pointY;
        }

        [DllImport("ole32.dll", ExactSpelling = true)]
        private static extern int CoCreateInstance(
            ref Guid rclsid,
            IntPtr pUnkOuter,
            uint dwClsContext,
            ref Guid riid,
            out IntPtr ppv);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool PeekMessageW(
            out NativeMessage message,
            IntPtr hwnd,
            uint filterMin,
            uint filterMax,
            uint removeMessage);

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool TranslateMessage(ref NativeMessage message);

        [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        private static extern IntPtr DispatchMessageW(ref NativeMessage message);
    }
}
