using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace InkCanvas.Launcher
{
    internal static partial class Program
    {
        private const string RuntimeDirectoryName = "runtime";
        private const string RuntimeInstallZipArg = "--runtime-install-zip=";
        private const string RuntimeInstallDirArg = "--runtime-install-dir=";
        private const string RuntimeRootArg = "--runtime-root=";
        private const string RuntimeErrorFileArg = "--runtime-error-file=";
        private const string IgnoreSystemRuntimeArg = "--ignore-system-runtime";
        private const long MaxRuntimeArchiveBytes = 512L * 1024 * 1024;
        private const int MaxRuntimeArchiveEntries = 20000;

        private static bool TryHandleElevatedRuntimeInstall(string[] args, out int exitCode)
        {
            exitCode = 0;
            string zipPath = GetArgumentValue(args, RuntimeInstallZipArg);
            string sourceDirectory = GetArgumentValue(args, RuntimeInstallDirArg);
            if (string.IsNullOrWhiteSpace(zipPath) && string.IsNullOrWhiteSpace(sourceDirectory))
                return false;

            string runtimeRoot = GetArgumentValue(args, RuntimeRootArg);
            string errorFile = GetArgumentValue(args, RuntimeErrorFileArg);
            try
            {
                if (string.IsNullOrWhiteSpace(runtimeRoot))
                    throw new InvalidOperationException("runtime 安装缺少目标目录");
                if (!string.IsNullOrWhiteSpace(zipPath))
                    InstallRuntimeZip(zipPath, runtimeRoot);
                else
                    InstallRuntimeDirectory(sourceDirectory, runtimeRoot);
                exitCode = 0;
            }
            catch (Exception ex)
            {
                exitCode = 1;
                if (!string.IsNullOrWhiteSpace(errorFile))
                {
                    try { File.WriteAllText(errorFile, ex.ToString(), Encoding.UTF8); }
                    catch { }
                }
            }
            return true;
        }

        private static void EnsureRuntimeAvailable(
            string installRoot,
            string[] args,
            out string privateRuntimeRoot,
            out string[] forwardedArgs)
        {
            privateRuntimeRoot = null;
            bool ignoreSystemRuntime = args != null && args.Any(arg =>
                string.Equals(arg, IgnoreSystemRuntimeArg, StringComparison.OrdinalIgnoreCase));
            var explicitZips = new List<string>();
            var forwarded = new List<string>();
            foreach (string arg in args ?? Array.Empty<string>())
            {
                if (string.Equals(arg, IgnoreSystemRuntimeArg, StringComparison.OrdinalIgnoreCase))
                    continue;
                if (!string.IsNullOrWhiteSpace(arg)
                    && !arg.StartsWith("--", StringComparison.Ordinal)
                    && arg.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)
                    && File.Exists(arg))
                {
                    explicitZips.Add(Path.GetFullPath(arg));
                }
                else
                {
                    forwarded.Add(arg);
                }
            }
            forwardedArgs = forwarded.ToArray();

            string rid = GetRuntimeRid();
            string runtimeRoot = Path.Combine(installRoot, RuntimeDirectoryName, rid);

            // 1. 私有 runtime 文件夹优先级最高。
            if (TryFindInstalledRuntime(runtimeRoot, out _))
            {
                privateRuntimeRoot = runtimeRoot;
                return;
            }

            var errors = new List<string>();
            var attemptedZips = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // 2. runtime zip：显式拖入的优先，其次才是软件目录中的 zip。
            foreach (string zipPath in explicitZips.Concat(FindRuntimeZipCandidates(installRoot, rid)))
            {
                string fullPath = Path.GetFullPath(zipPath);
                if (!attemptedZips.Add(fullPath))
                    continue;
                try
                {
                    InstallRuntimeZipWithFallback(fullPath, runtimeRoot, installRoot);
                    privateRuntimeRoot = runtimeRoot;
                    return;
                }
                catch (Exception ex)
                {
                    errors.Add($"{Path.GetFileName(fullPath)}: {ex.Message}");
                }
            }

            // 3. 最后回退到本机已安装的 .NET Runtime/SDK。
            if (!ignoreSystemRuntime && TryFindGlobalRuntime(out _))
                return;

            // 4. 先下载官方 EXE 静默安装并复制到私有目录；失败时再回退到 ZIP + SDK Range。
            RuntimeDownloadResult downloadedRuntime = null;
            bool installerCancelledByUser = false;
            try
            {
                downloadedRuntime = InstallRuntimeWithOfficialInstaller(rid, GetArchitectureToken());
                InstallRuntimeDirectoryWithFallback(
                    downloadedRuntime.StagingDirectory,
                    runtimeRoot,
                    installRoot);
                privateRuntimeRoot = runtimeRoot;
                return;
            }
            catch (OperationCanceledException)
            {
                errors.Add("自动下载 runtime 已取消");
                installerCancelledByUser = true;
            }
            catch (Exception ex)
            {
                errors.Add("官方安装器方案失败，将回退到 ZIP 方案: " + ex.Message);
            }
            finally
            {
                if (downloadedRuntime != null)
                    TryDeleteDirectory(downloadedRuntime.TempRoot);
            }

            if (!installerCancelledByUser)
            {
                downloadedRuntime = null;
                try
                {
                    downloadedRuntime = DownloadRuntimeWithProgress(rid, GetArchitectureToken());
                    InstallRuntimeDirectoryWithFallback(
                        downloadedRuntime.StagingDirectory,
                        runtimeRoot,
                        installRoot);
                    privateRuntimeRoot = runtimeRoot;
                    return;
                }
                catch (OperationCanceledException)
                {
                    errors.Add("ZIP 自动下载 runtime 已取消");
                }
                catch (Exception ex)
                {
                    errors.Add("ZIP 自动下载 runtime 失败: " + ex.Message);
                }
                finally
                {
                    if (downloadedRuntime != null)
                        TryDeleteDirectory(downloadedRuntime.TempRoot);
                }
            }

            if (errors.Count > 0)
                throw new InvalidDataException(
                    "runtime 安装失败，且本机未找到可用的 .NET 10 Runtime/SDK：\r\n" +
                    string.Join("\r\n", errors));

            throw new FileNotFoundException(
                "未找到 .NET 10 运行时，自动下载也未成功。请把对应架构的 runtime 文件夹放到 runtime\\win-<架构>，或把 runtime zip 放到软件目录/拖到启动器上，也可以安装本机 .NET 10 Desktop Runtime。");
        }

        private static void ApplyRuntimeEnvironment(ProcessStartInfo startInfo, string privateRuntimeRoot)
        {
            if (string.IsNullOrWhiteSpace(privateRuntimeRoot))
                return;

            startInfo.Environment["DOTNET_ROOT"] = privateRuntimeRoot;
            string architectureVariable = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X86 => "DOTNET_ROOT_X86",
                Architecture.Arm64 => "DOTNET_ROOT_ARM64",
                _ => "DOTNET_ROOT_X64"
            };
            startInfo.Environment[architectureVariable] = privateRuntimeRoot;
            startInfo.Environment["DOTNET_MULTILEVEL_LOOKUP"] = "0";
        }

        private static string GetRuntimeRid()
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X86 => "win-x86",
                Architecture.Arm64 => "win-arm64",
                Architecture.X64 => "win-x64",
                _ => throw new PlatformNotSupportedException("不支持的运行时架构")
            };
        }

        private static string GetArchitectureToken()
        {
            return RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X86 => "x86",
                Architecture.Arm64 => "arm64",
                _ => "x64"
            };
        }

        private sealed class InstalledRuntimeLayout
        {
            public Version FxrVersion { get; set; }
            public string FxrVersionName { get; set; }
            public Version NetCoreVersion { get; set; }
            public string NetCoreVersionName { get; set; }
            public Version DesktopVersion { get; set; }
            public string DesktopVersionName { get; set; }
        }

        private static bool TryFindInstalledRuntime(string runtimeRoot, out Version bestVersion)
        {
            if (TryFindInstalledRuntimeLayout(runtimeRoot, out InstalledRuntimeLayout layout))
            {
                bestVersion = layout.DesktopVersion;
                return true;
            }
            bestVersion = null;
            return false;
        }

        private static bool TryFindInstalledRuntimeLayout(string runtimeRoot, out InstalledRuntimeLayout layout)
        {
            layout = null;
            try
            {
                string netCoreRoot = Path.Combine(runtimeRoot, "shared", "Microsoft.NETCore.App");
                string desktopRoot = Path.Combine(runtimeRoot, "shared", "Microsoft.WindowsDesktop.App");
                string fxrRoot = Path.Combine(runtimeRoot, "host", "fxr");
                if (!Directory.Exists(netCoreRoot) || !Directory.Exists(desktopRoot) || !Directory.Exists(fxrRoot))
                    return false;

                // hostfxr 向上兼容：只要存在 >= 10.0 的 hostfxr.dll（例如 10.0.17 或 11.0.1），即可承载 .NET 10 应用。
                Version bestFxrVersion = null;
                string bestFxrName = null;
                foreach (string directory in Directory.EnumerateDirectories(fxrRoot))
                {
                    string name = Path.GetFileName(directory);
                    if (!TryParseRuntimeVersion(name, out Version version) || version.Major < 10)
                        continue;
                    string hostfxrPath = Path.Combine(directory, "hostfxr.dll");
                    if (!File.Exists(hostfxrPath) || !MatchesCurrentArchitecture(hostfxrPath))
                        continue;
                    if (bestFxrVersion == null || version > bestFxrVersion)
                    {
                        bestFxrVersion = version;
                        bestFxrName = name;
                    }
                }
                if (bestFxrVersion == null)
                    return false;

                var netCoreVersions = new List<(Version Version, string Name)>();
                foreach (string directory in Directory.EnumerateDirectories(netCoreRoot))
                {
                    string name = Path.GetFileName(directory);
                    if (!TryParseRuntimeVersion(name, out Version version) || version.Major != 10)
                        continue;
                    string coreclrPath = Path.Combine(directory, "coreclr.dll");
                    if (!File.Exists(coreclrPath) || !MatchesCurrentArchitecture(coreclrPath))
                        continue;
                    netCoreVersions.Add((version, name));
                }
                if (netCoreVersions.Count == 0)
                    return false;

                Version bestDesktopVersion = null;
                string bestDesktopName = null;
                Version matchedNetCoreVersion = null;
                string matchedNetCoreName = null;
                foreach (string directory in Directory.EnumerateDirectories(desktopRoot))
                {
                    string name = Path.GetFileName(directory);
                    if (!TryParseRuntimeVersion(name, out Version desktopVersion) || desktopVersion.Major != 10)
                        continue;
                    if (!File.Exists(Path.Combine(directory, "PresentationFramework.dll")))
                        continue;

                    // 优先同版本号 Microsoft.NETCore.App，否则选择 >= desktopVersion 的最高 .NET 10 patch
                    var exactNetCore = netCoreVersions
                        .FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
                    var chosenNetCore = exactNetCore.Version != null
                        ? exactNetCore
                        : netCoreVersions
                            .Where(item => item.Version >= desktopVersion)
                            .OrderByDescending(item => item.Version)
                            .FirstOrDefault();
                    if (chosenNetCore.Version == null)
                        continue;

                    if (bestDesktopVersion == null || desktopVersion > bestDesktopVersion)
                    {
                        bestDesktopVersion = desktopVersion;
                        bestDesktopName = name;
                        matchedNetCoreVersion = chosenNetCore.Version;
                        matchedNetCoreName = chosenNetCore.Name;
                    }
                }

                if (bestDesktopVersion == null)
                    return false;

                layout = new InstalledRuntimeLayout
                {
                    FxrVersion = bestFxrVersion,
                    FxrVersionName = bestFxrName,
                    NetCoreVersion = matchedNetCoreVersion,
                    NetCoreVersionName = matchedNetCoreName,
                    DesktopVersion = bestDesktopVersion,
                    DesktopVersionName = bestDesktopName
                };
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool TryParseRuntimeVersion(string name, out Version version)
        {
            version = null;
            if (string.IsNullOrWhiteSpace(name)) return false;
            int dashIndex = name.IndexOf('-');
            string core = dashIndex >= 0 ? name.Substring(0, dashIndex) : name;
            return Version.TryParse(core, out version);
        }

        private static bool TryFindGlobalRuntime(out Version version)
        {
            if (TryFindGlobalRuntimeRoot(out _, out InstalledRuntimeLayout layout))
            {
                version = layout.DesktopVersion;
                return true;
            }
            version = null;
            return false;
        }

        private static bool TryFindGlobalRuntimeRoot(out string runtimeRoot, out InstalledRuntimeLayout layout)
        {
            runtimeRoot = null;
            layout = null;
            var roots = new List<string>();
            string dotnetRoot = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            if (!string.IsNullOrWhiteSpace(dotnetRoot))
                roots.Add(dotnetRoot);
            string architectureVariable = RuntimeInformation.ProcessArchitecture switch
            {
                Architecture.X86 => "DOTNET_ROOT_X86",
                Architecture.Arm64 => "DOTNET_ROOT_ARM64",
                _ => "DOTNET_ROOT_X64"
            };
            string architectureRoot = Environment.GetEnvironmentVariable(architectureVariable);
            if (!string.IsNullOrWhiteSpace(architectureRoot))
                roots.Add(architectureRoot);
            string programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            if (!string.IsNullOrWhiteSpace(programFiles))
            {
                // ARM64 Windows 上 x64 运行时安装在 Program Files\dotnet\x64，主 dotnet 目录是 ARM64
                if (RuntimeInformation.OSArchitecture == Architecture.Arm64 &&
                    RuntimeInformation.ProcessArchitecture == Architecture.X64)
                {
                    roots.Add(Path.Combine(programFiles, "dotnet", "x64"));
                }
                roots.Add(Path.Combine(programFiles, "dotnet"));
            }
            foreach (string root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (TryFindInstalledRuntimeLayout(root, out layout))
                {
                    runtimeRoot = root;
                    return true;
                }
            }
            return false;
        }

        private static List<string> FindRuntimeZipCandidates(string installRoot, string rid)
        {
            if (!Directory.Exists(installRoot))
                return new List<string>();
            string arch = GetArchitectureToken();
            var searchRoots = new List<string> { installRoot };
            string runtimeDirectory = Path.Combine(installRoot, RuntimeDirectoryName);
            if (Directory.Exists(runtimeDirectory))
                searchRoots.Add(runtimeDirectory);

            return searchRoots
                .SelectMany(root => Directory.EnumerateFiles(root, "*.zip", SearchOption.TopDirectoryOnly))
                .Where(path => Path.GetFileName(path).IndexOf("runtime", StringComparison.OrdinalIgnoreCase) >= 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(path =>
                {
                    string name = Path.GetFileName(path);
                    return name.IndexOf(rid, StringComparison.OrdinalIgnoreCase) >= 0
                        || name.IndexOf(arch, StringComparison.OrdinalIgnoreCase) >= 0;
                })
                .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private static void InstallRuntimeZipWithFallback(string zipPath, string runtimeRoot, string installRoot)
        {
            try
            {
                InstallRuntimeZip(zipPath, runtimeRoot);
            }
            catch (Exception ex) when (IsAccessDenied(ex))
            {
                InstallRuntimeZipElevated(zipPath, runtimeRoot, installRoot);
            }
        }

        private static void InstallRuntimeDirectoryWithFallback(
            string sourceDirectory,
            string runtimeRoot,
            string installRoot)
        {
            try
            {
                InstallRuntimeDirectory(sourceDirectory, runtimeRoot);
            }
            catch (Exception ex) when (IsAccessDenied(ex))
            {
                InstallRuntimeDirectoryElevated(sourceDirectory, runtimeRoot, installRoot);
            }
        }

        private static bool IsAccessDenied(Exception ex)
        {
            for (Exception current = ex; current != null; current = current.InnerException)
            {
                if (current is UnauthorizedAccessException)
                    return true;
                if ((current.HResult & 0xFFFF) == 5)
                    return true;
            }
            return false;
        }

        private static void InstallRuntimeZipElevated(string zipPath, string runtimeRoot, string installRoot)
        {
            string errorFile = Path.Combine(Path.GetTempPath(),
                $"ICC.RuntimeInstall.{Guid.NewGuid():N}.err");
            try
            {
                string exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    exePath = Process.GetCurrentProcess().MainModule.FileName;
                var startInfo = new ProcessStartInfo(exePath)
                {
                    Arguments = $"{RuntimeInstallZipArg}\"{zipPath}\" {RuntimeRootArg}\"{runtimeRoot}\" {RuntimeErrorFileArg}\"{errorFile}\"",
                    WorkingDirectory = installRoot,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using Process process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("无法启动管理员 runtime 安装进程");
                if (!process.WaitForExit(300000))
                    throw new TimeoutException("等待管理员安装 runtime 超时");
                if (process.ExitCode != 0)
                {
                    string detail = File.Exists(errorFile)
                        ? File.ReadAllText(errorFile, Encoding.UTF8).Trim()
                        : $"exit={process.ExitCode}";
                    throw new InvalidOperationException("管理员安装 runtime 失败：" + detail);
                }
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("需要管理员权限才能把 runtime 写入软件目录，已取消 UAC 授权。", ex);
            }
            finally
            {
                TryDeleteFile(errorFile);
            }
        }

        private static void InstallRuntimeDirectoryElevated(
            string sourceDirectory,
            string runtimeRoot,
            string installRoot)
        {
            string errorFile = Path.Combine(Path.GetTempPath(),
                $"ICC.RuntimeInstall.{Guid.NewGuid():N}.err");
            try
            {
                string exePath = Environment.ProcessPath;
                if (string.IsNullOrWhiteSpace(exePath))
                    exePath = Process.GetCurrentProcess().MainModule.FileName;
                var startInfo = new ProcessStartInfo(exePath)
                {
                    Arguments = $"{RuntimeInstallDirArg}\"{sourceDirectory}\" {RuntimeRootArg}\"{runtimeRoot}\" {RuntimeErrorFileArg}\"{errorFile}\"",
                    WorkingDirectory = installRoot,
                    UseShellExecute = true,
                    Verb = "runas",
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using Process process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("无法启动管理员 runtime 安装进程");
                if (!process.WaitForExit(300000))
                    throw new TimeoutException("等待管理员安装 runtime 超时");
                if (process.ExitCode != 0)
                {
                    string detail = File.Exists(errorFile)
                        ? File.ReadAllText(errorFile, Encoding.UTF8).Trim()
                        : $"exit={process.ExitCode}";
                    throw new InvalidOperationException("管理员安装 runtime 失败：" + detail);
                }
            }
            catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
            {
                throw new InvalidOperationException("需要管理员权限才能把 runtime 写入软件目录，已取消 UAC 授权。", ex);
            }
            finally
            {
                TryDeleteFile(errorFile);
            }
        }

        private static void InstallRuntimeZip(string zipPath, string runtimeRoot)
        {
            if (!File.Exists(zipPath))
                throw new FileNotFoundException("runtime zip 不存在", zipPath);

            string normalizedRuntimeRoot = NormalizeDirectory(runtimeRoot);
            string runtimeParent = Path.GetDirectoryName(normalizedRuntimeRoot)
                ?? throw new InvalidOperationException("runtime 目录无效");
            Directory.CreateDirectory(runtimeParent);
            string staging = Path.Combine(runtimeParent, ".staging-" + Guid.NewGuid().ToString("N"));
            bool moved = false;
            try
            {
                Directory.CreateDirectory(staging);
                ExtractRuntimeZip(zipPath, staging);
                if (!TryFindInstalledRuntimeLayout(staging, out _))
                    throw new InvalidDataException($"ZIP 中缺少匹配当前架构（{GetRuntimeRid()}）的 .NET 10 Runtime 组件（host/fxr、Microsoft.NETCore.App 或 Microsoft.WindowsDesktop.App）。");

                if (!Directory.Exists(normalizedRuntimeRoot))
                {
                    Directory.Move(staging, normalizedRuntimeRoot);
                    moved = true;
                }
                else
                {
                    MergeRuntimeDirectory(staging, normalizedRuntimeRoot);
                }

                if (!TryFindInstalledRuntime(normalizedRuntimeRoot, out _))
                    throw new InvalidDataException("runtime 安装后校验失败。");
            }
            finally
            {
                if (!moved)
                    TryDeleteDirectory(staging);
            }
        }

        private static void InstallRuntimeDirectory(string sourceDirectory, string runtimeRoot)
        {
            if (!Directory.Exists(sourceDirectory))
                throw new DirectoryNotFoundException("runtime 源目录不存在: " + sourceDirectory);

            string normalizedRuntimeRoot = NormalizeDirectory(runtimeRoot);
            string runtimeParent = Path.GetDirectoryName(normalizedRuntimeRoot)
                ?? throw new InvalidOperationException("runtime 目录无效");
            Directory.CreateDirectory(runtimeParent);
            string staging = Path.Combine(runtimeParent, ".staging-" + Guid.NewGuid().ToString("N"));
            bool moved = false;
            try
            {
                CopyDirectory(sourceDirectory, staging);
                if (!TryFindInstalledRuntimeLayout(staging, out _))
                    throw new InvalidDataException($"runtime 目录缺少匹配当前架构（{GetRuntimeRid()}）的 .NET 10 Runtime 组件（host/fxr、Microsoft.NETCore.App 或 Microsoft.WindowsDesktop.App）。");

                if (!Directory.Exists(normalizedRuntimeRoot))
                {
                    Directory.Move(staging, normalizedRuntimeRoot);
                    moved = true;
                }
                else
                {
                    MergeRuntimeDirectory(staging, normalizedRuntimeRoot);
                }

                if (!TryFindInstalledRuntime(normalizedRuntimeRoot, out _))
                    throw new InvalidDataException("runtime 安装后校验失败。");
            }
            finally
            {
                if (!moved)
                    TryDeleteDirectory(staging);
            }
        }

        private static void ExtractRuntimeZip(string zipPath, string destinationRoot)
        {
            using var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);
            if (archive.Entries.Count > MaxRuntimeArchiveEntries)
                throw new InvalidDataException("runtime zip 条目数量异常");

            long totalBytes = 0;
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string normalizedName = entry.FullName.Replace('\\', '/');
                if (string.IsNullOrEmpty(normalizedName))
                    continue;

                int unixMode = (entry.ExternalAttributes >> 16) & 0xFFFF;
                if ((unixMode & 0xF000) == 0xA000)
                    throw new InvalidDataException("runtime zip 不允许包含符号链接");

                string destination = ResolveSafeArchivePath(destinationRoot, normalizedName);
                if (normalizedName.EndsWith("/", StringComparison.Ordinal))
                {
                    Directory.CreateDirectory(destination);
                    continue;
                }

                totalBytes = checked(totalBytes + entry.Length);
                if (totalBytes > MaxRuntimeArchiveBytes)
                    throw new InvalidDataException("runtime zip 解压后体积过大");

                string parent = Path.GetDirectoryName(destination);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);
                entry.ExtractToFile(destination, overwrite: true);
            }
        }

        private static string ResolveSafeArchivePath(string destinationRoot, string normalizedName)
        {
            string trimmed = normalizedName.TrimEnd('/');
            if (string.IsNullOrWhiteSpace(trimmed)
                || trimmed.StartsWith("/", StringComparison.Ordinal)
                || trimmed.Contains(':'))
                throw new InvalidDataException("runtime zip 包含非法路径");

            string[] segments = trimmed.Split('/');
            foreach (string segment in segments)
            {
                if (string.IsNullOrEmpty(segment) || segment == "." || segment == "..")
                    throw new InvalidDataException("runtime zip 包含非法路径");
            }

            string candidate = CombineArchivePath(destinationRoot, segments);
            string normalizedRoot = Path.GetFullPath(destinationRoot);
            string rootPrefix = normalizedRoot.EndsWith(Path.DirectorySeparatorChar.ToString(), StringComparison.Ordinal)
                ? normalizedRoot
                : normalizedRoot + Path.DirectorySeparatorChar;
            if (!candidate.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("runtime zip 条目越出目标目录");
            return candidate;
        }

        private static string CombineArchivePath(string destinationRoot, string[] segments)
        {
            return Path.GetFullPath(Path.Combine(destinationRoot, Path.Combine(segments)));
        }

        private static bool MatchesCurrentArchitecture(string pePath)
        {
            try
            {
                using var stream = new FileStream(pePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: true);
                if (stream.Length < 64 || reader.ReadUInt16() != 0x5A4D)
                    return false;
                stream.Position = 0x3C;
                int peOffset = reader.ReadInt32();
                if (peOffset <= 0 || peOffset + 6 > stream.Length)
                    return false;
                stream.Position = peOffset;
                if (reader.ReadUInt32() != 0x00004550)
                    return false;
                ushort machine = reader.ReadUInt16();
                ushort expected = RuntimeInformation.ProcessArchitecture switch
                {
                    Architecture.X86 => 0x014C,
                    Architecture.Arm64 => 0xAA64,
                    _ => 0x8664
                };
                return machine == expected;
            }
            catch
            {
                return false;
            }
        }

        private static void MergeRuntimeDirectory(string source, string destination)
        {
            foreach (string sourceFile in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, sourceFile);
                string target = Path.Combine(destination, relative);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);
                File.Move(sourceFile, target, overwrite: true);
            }
        }

        private static void CopyDirectory(string source, string destination)
        {
            Directory.CreateDirectory(destination);
            foreach (string directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, directory);
                Directory.CreateDirectory(Path.Combine(destination, relative));
            }
            foreach (string sourceFile in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string relative = Path.GetRelativePath(source, sourceFile);
                string target = Path.Combine(destination, relative);
                string parent = Path.GetDirectoryName(target);
                if (!string.IsNullOrWhiteSpace(parent))
                    Directory.CreateDirectory(parent);
                File.Copy(sourceFile, target, overwrite: true);
            }
        }

        private static string GetArgumentValue(string[] args, string prefix)
        {
            if (args == null)
                return null;
            foreach (string arg in args)
            {
                if (arg != null && arg.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    return arg.Substring(prefix.Length).Trim().Trim('"');
            }
            return null;
        }
    }
}
