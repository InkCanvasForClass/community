using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Xml.Linq;

namespace InkCanvas.DevTools
{
    public enum BuildMode
    {
        Debug,
        Release,
        Publish
    }

    public enum BuildArchitecture
    {
        X64,
        X86,
        Arm64
    }

    public enum RuntimeSelection
    {
        FrameworkDependent
    }

    public enum OutputLayout
    {
        Standard,
        LauncherLayout
    }

    public sealed class ProjectDefinition
    {
        public string DisplayName { get; }
        public string ProjectDirectory { get; }
        public bool IsExecutable { get; }
        public string ExecutableName { get; }

        public ProjectDefinition(string displayName, string projectDirectory, bool isExecutable, string executableName)
        {
            DisplayName = displayName;
            ProjectDirectory = projectDirectory;
            IsExecutable = isExecutable;
            ExecutableName = executableName;
        }

        public string Key => ProjectDirectory.Replace('\\', '/');
        public string ProcessName => IsExecutable ? Path.GetFileNameWithoutExtension(ExecutableName) : null;

        public override string ToString() => DisplayName;
    }

    public sealed class BuildRunner
    {
        private const string MainProjectDirectory = "Ink Canvas";
        private const string LauncherProjectDirectory = "InkCanvas.Launcher";
        private const string LauncherExecutableName = "InkCanvasForClass.exe";
        private const string RawInputHelperExecutableName = "InkCanvas.RawInputHelper.exe";

        public string RepositoryRoot { get; }

        public static IReadOnlyList<ProjectDefinition> Projects { get; } = new[]
        {
            new ProjectDefinition("InkCanvasForClass（主程序）", MainProjectDirectory, true, LauncherExecutableName),
            new ProjectDefinition("InkCanvas.RawInputHelper（RawInput 辅助进程）", "InkCanvas.RawInputHelper", true, RawInputHelperExecutableName),
            new ProjectDefinition("InkCanvas.Controls（DLL）", "InkCanvas.Controls", false, null),
            new ProjectDefinition("InkCanvas.PluginSdk（DLL）", "InkCanvas.PluginSdk", false, null),
            new ProjectDefinition("InkCanvas.PptAgent.Contracts（DLL）", "InkCanvas.PPTAgent.Contracts", false, null),
            new ProjectDefinition("InkCanvas.SettingsTreeView", "InkCanvas.SettingsTreeView", true, "InkCanvas.SettingsTreeView.exe"),
            new ProjectDefinition("InkCanvas.LiquidGlassMagHost", "InkCanvas.LiquidGlassMagHost", true, "InkCanvas.LiquidGlassMagHost.exe"),
            new ProjectDefinition("InkCanvas.ReleaseManager（发版管理器）", "tools/InkCanvas.ReleaseManager", true, "InkCanvas.ReleaseManager.exe")
        };

        public BuildRunner(string repositoryRoot)
        {
            RepositoryRoot = repositoryRoot ?? throw new ArgumentNullException(nameof(repositoryRoot));
        }

        public static string GetPlatformName(BuildArchitecture architecture)
        {
            return architecture switch
            {
                BuildArchitecture.X64 => "x64",
                BuildArchitecture.X86 => "x86",
                BuildArchitecture.Arm64 => "ARM64",
                _ => throw new ArgumentOutOfRangeException(nameof(architecture))
            };
        }

        public static string GetRuntimeIdentifier(BuildArchitecture architecture)
        {
            return architecture switch
            {
                BuildArchitecture.X64 => "win-x64",
                BuildArchitecture.X86 => "win-x86",
                BuildArchitecture.Arm64 => "win-arm64",
                _ => throw new ArgumentOutOfRangeException(nameof(architecture))
            };
        }

        public bool SupportsLauncherLayout(ProjectDefinition project)
        {
            return project != null &&
                   string.Equals(project.ProjectDirectory, MainProjectDirectory, StringComparison.OrdinalIgnoreCase);
        }

        public string GetWorkingDirectory(ProjectDefinition project)
        {
            return GetWorkingDirectory(project.ProjectDirectory);
        }

        private string GetWorkingDirectory(string projectDirectory)
        {
            return Path.Combine(RepositoryRoot, projectDirectory);
        }

        public string GetTargetFrameworkDirectory(ProjectDefinition project)
        {
            string tfm = ReadProjectProperty(project, "TargetFramework");
            if (string.IsNullOrWhiteSpace(tfm)) return "unknown";
            if (tfm.StartsWith("net10", StringComparison.OrdinalIgnoreCase)) return "net10";
            if (tfm.StartsWith("net6", StringComparison.OrdinalIgnoreCase)) return "net6";
            return tfm;
        }

        public string GetOutputDirectory(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime)
        {
            string bucket = mode switch
            {
                BuildMode.Debug => "Debug",
                BuildMode.Release => "Release",
                BuildMode.Publish => "Publish",
                _ => throw new ArgumentOutOfRangeException(nameof(mode))
            };

            return Path.Combine(
                GetWorkingDirectory(project),
                "bin",
                bucket,
                GetPlatformName(architecture),
                GetTargetFrameworkDirectory(project));
        }

        public string GetOutputDirectory(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime,
            OutputLayout outputLayout)
        {
            string standard = GetOutputDirectory(project, mode, architecture, runtime);
            return outputLayout == OutputLayout.LauncherLayout && SupportsLauncherLayout(project)
                ? Path.Combine(standard, "launcher-layout")
                : standard;
        }

        public string GetExecutablePath(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime,
            OutputLayout outputLayout)
        {
            if (!project.IsExecutable) return null;

            string outputDir = GetOutputDirectory(project, mode, architecture, runtime, outputLayout);
            if (outputLayout == OutputLayout.LauncherLayout && SupportsLauncherLayout(project))
            {
                string launcher = Path.Combine(outputDir, LauncherExecutableName);
                return File.Exists(launcher) ? launcher : null;
            }

            string direct = Path.Combine(outputDir, project.ExecutableName);
            if (File.Exists(direct)) return direct;
            if (!Directory.Exists(outputDir)) return null;

            return Directory
                .GetFiles(outputDir, project.ExecutableName, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .FirstOrDefault();
        }

        public async Task<int> RunDotnetAsync(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime,
            OutputLayout outputLayout,
            IProgress<string> output)
        {
            if (outputLayout == OutputLayout.LauncherLayout && SupportsLauncherLayout(project))
                return await RunLauncherLayoutAsync(project, mode, architecture, runtime, output).ConfigureAwait(false);

            bool canSkipRefs = mode != BuildMode.Publish
                && project.IsExecutable
                && HasAllHelperOutputs(project, mode, architecture, runtime);
            IReadOnlyList<string> args = GetDotnetArguments(project, mode, architecture, runtime, canSkipRefs);
            string workingDirectory = GetWorkingDirectory(project);
            string expectedOutput = GetOutputDirectory(project, mode, architecture, runtime);

            if (canSkipRefs)
                output?.Report("（辅助进程产物已存在，本次跳过其重新编译）\n");

            output?.Report(
                $"> dotnet {FormatArguments(args)}\n" +
                $"  目录：{workingDirectory}\n" +
                $"  输出：{expectedOutput}\n");

            return await RunProcessAsync("dotnet", args, workingDirectory, output).ConfigureAwait(false);
        }

        public IReadOnlyList<string> GetDotnetArguments(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime,
            bool skipProjectReferences)
        {
            var args = new List<string>();
            string projectFile = GetProjectFilePath(project);
            switch (mode)
            {
                case BuildMode.Debug:
                    args.Add("build");
                    args.Add(projectFile);
                    args.Add("--configuration");
                    args.Add("Debug");
                    break;
                case BuildMode.Release:
                    args.Add("build");
                    args.Add(projectFile);
                    args.Add("--configuration");
                    args.Add("Release");
                    break;
                case BuildMode.Publish:
                    args.Add("publish");
                    args.Add(projectFile);
                    args.Add("--configuration");
                    args.Add("Release");
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(mode));
            }

            args.Add("-p:Platform=" + GetPlatformName(architecture));
            args.Add("--self-contained");
            args.Add("false");

            if (skipProjectReferences)
                args.Add("-p:BuildProjectReferences=false");

            return args;
        }

        private async Task<int> RunLauncherLayoutAsync(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime,
            IProgress<string> output)
        {
            string version;
            try
            {
                version = ReadVersion();
            }
            catch (Exception ex)
            {
                output?.Report($"[失败] 无法读取 version.json：{ex.Message}\n");
                return 1;
            }

            string layoutRoot = GetOutputDirectory(project, mode, architecture, runtime, OutputLayout.LauncherLayout);
            string appDirectory = Path.Combine(layoutRoot, $"app-{version}");
            string platform = GetPlatformName(architecture);
            string configuration = mode == BuildMode.Debug ? "Debug" : "Release";

            try
            {
                string appProjectFile = GetProjectFilePath(project);
                string launcherProjectFile = GetProjectFilePath(LauncherProjectDirectory);

                // 仅清理即将重建的版本目录；data、runtime 与其他 app-* 版本均由用户保留。
                PrepareDirectory(appDirectory, GetWorkingDirectory(project));
                Directory.CreateDirectory(layoutRoot);

                var appArgs = new List<string>
                {
                    "publish",
                    appProjectFile,
                    "--configuration", configuration,
                    "-p:Platform=" + platform,
                    "--self-contained", "false",
                    "--output", appDirectory
                };

                output?.Report($"> dotnet {FormatArguments(appArgs)}\n  输出：{layoutRoot}\n");
                int exitCode = await RunProcessAsync("dotnet", appArgs, GetWorkingDirectory(project), output)
                    .ConfigureAwait(false);
                if (exitCode != 0) return exitCode;

                string launcherTemp = Path.Combine(
                    Path.GetTempPath(),
                    "InkCanvasForClass",
                    "DevTools",
                    "launcher-" + Guid.NewGuid().ToString("N"));
                try
                {
                    var launcherArgs = new List<string>
                    {
                        "publish",
                        launcherProjectFile,
                        "--configuration", "Release",
                        "-p:Platform=" + platform,
                        "--self-contained", "true",
                        "--runtime", GetRuntimeIdentifier(architecture),
                        "--output", launcherTemp,
                        "-p:PublishAot=true",
                        "-p:StripSymbols=true",
                        "-p:DebugType=None",
                        "-p:DebugSymbols=false"
                    };

                    output?.Report($"> dotnet {FormatArguments(launcherArgs)}\n  启动器临时输出：{launcherTemp}\n");
                    exitCode = await RunProcessAsync(
                        "dotnet",
                        launcherArgs,
                        Path.Combine(RepositoryRoot, LauncherProjectDirectory),
                        output).ConfigureAwait(false);
                    if (exitCode != 0) return exitCode;

                    string launcherPath = Path.Combine(launcherTemp, LauncherExecutableName);
                    if (!File.Exists(launcherPath))
                    {
                        output?.Report($"[失败] 未找到根启动器：{launcherPath}\n");
                        return 1;
                    }

                    File.Copy(launcherPath, Path.Combine(layoutRoot, LauncherExecutableName), overwrite: true);
                }
                finally
                {
                    TryDeleteDirectory(launcherTemp);
                }

                var prepareArgs = new List<string>
                {
                    "run",
                    "--project", Path.Combine("tools", "InkCanvas.Pack", "InkCanvas.Pack.csproj"),
                    "--configuration", "Release",
                    "--",
                    "--prepare-only",
                    "--source", layoutRoot,
                    "--version", version
                };
                output?.Report($"> dotnet {FormatArguments(prepareArgs)}\n");
                exitCode = await RunProcessAsync("dotnet", prepareArgs, RepositoryRoot, output)
                    .ConfigureAwait(false);
                if (exitCode != 0) return exitCode;

                output?.Report($"[完成] 启动器布局已生成：{layoutRoot}\n");
                return 0;
            }
            catch (Exception ex)
            {
                output?.Report($"[失败] 生成启动器布局异常：{ex.Message}\n");
                return 1;
            }
        }

        private async Task<int> RunProcessAsync(
            string fileName,
            IReadOnlyList<string> args,
            string workingDirectory,
            IProgress<string> output)
        {
            var psi = new ProcessStartInfo
            {
                FileName = fileName,
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            foreach (string arg in args)
                psi.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, e) =>
            {
                if (e.Data != null) output?.Report(e.Data + "\n");
            };
            process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data != null) output?.Report(e.Data + "\n");
            };

            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            await process.WaitForExitAsync().ConfigureAwait(false);
            process.WaitForExit();
            output?.Report($"\n[进程退出码 {process.ExitCode}]\n");
            return process.ExitCode;
        }

        private string ReadVersion()
        {
            string path = Path.Combine(RepositoryRoot, "version.json");
            using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
            if (!document.RootElement.TryGetProperty("version", out JsonElement versionElement))
                throw new InvalidDataException("version.json 缺少 version 字段");
            string version = versionElement.GetString()?.Trim().TrimStart('v', 'V');
            if (string.IsNullOrWhiteSpace(version))
                throw new InvalidDataException("version.json 的 version 字段为空");
            return version;
        }

        private static void PrepareDirectory(string targetDirectory, string projectDirectory)
        {
            string binRoot = Path.GetFullPath(Path.Combine(projectDirectory, "bin"))
                .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string target = Path.GetFullPath(targetDirectory);
            if (!target.StartsWith(binRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"输出目录不在项目的 bin 目录内：{target}");
            if (Directory.Exists(target))
                Directory.Delete(target, recursive: true);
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

        private static string FormatArguments(IEnumerable<string> args)
        {
            return string.Join(" ", args.Select(arg =>
                string.IsNullOrWhiteSpace(arg) || arg.IndexOfAny(new[] { ' ', '\t' }) >= 0
                    ? "\"" + arg.Replace("\"", "\\\"") + "\""
                    : arg));
        }

        private bool HasAllHelperOutputs(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime)
        {
            try
            {
                string outputDir = GetOutputDirectory(project, mode, architecture, runtime);
                return File.Exists(Path.Combine(outputDir, "InkCanvas.LiquidGlassMagHost.exe")) &&
                       File.Exists(Path.Combine(outputDir, "InkCanvas.IACoreHelper.exe")) &&
                       File.Exists(Path.Combine(outputDir, RawInputHelperExecutableName));
            }
            catch
            {
                return false;
            }
        }

        public string ReadProjectProperty(ProjectDefinition project, string propertyName)
        {
            string csproj = FindProjectFile(project.ProjectDirectory);
            if (csproj == null) return null;

            try
            {
                XDocument doc = XDocument.Load(csproj);
                return doc.Descendants()
                    .FirstOrDefault(element => element.Name.LocalName == propertyName)
                    ?.Value.Trim();
            }
            catch
            {
                return null;
            }
        }

        private string GetProjectFilePath(ProjectDefinition project)
        {
            return GetProjectFilePath(project.ProjectDirectory);
        }

        private string GetProjectFilePath(string projectDirectory)
        {
            string projectFile = FindProjectFile(projectDirectory);
            if (projectFile == null)
                throw new FileNotFoundException($"未找到项目文件：{GetWorkingDirectory(projectDirectory)}");
            return projectFile;
        }

        private string FindProjectFile(string projectDirectory)
        {
            string dir = GetWorkingDirectory(projectDirectory);
            if (!Directory.Exists(dir)) return null;

            return Directory
                .EnumerateFiles(dir, "*.csproj", SearchOption.TopDirectoryOnly)
                .Where(path => !path.EndsWith("_wpftmp.csproj", StringComparison.OrdinalIgnoreCase))
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
        }

        public int KillProjectProcesses(ProjectDefinition project)
        {
            if (!project.IsExecutable) return 0;

            int killed = 0;
            string processName = project.ProcessName;
            try
            {
                foreach (Process process in Process.GetProcessesByName(processName))
                {
                    try
                    {
                        process.Kill();
                        process.WaitForExit(3000);
                        killed++;
                    }
                    catch
                    {
                    }
                    finally
                    {
                        process.Dispose();
                    }
                }
            }
            catch
            {
            }
            return killed;
        }

        public bool TryLaunch(
            ProjectDefinition project,
            BuildMode mode,
            BuildArchitecture architecture,
            RuntimeSelection runtime,
            OutputLayout outputLayout,
            out string message)
        {
            string exePath = GetExecutablePath(project, mode, architecture, runtime, outputLayout);
            if (string.IsNullOrEmpty(exePath))
            {
                message = project.IsExecutable
                    ? $"未找到可执行文件，请先构建：{GetOutputDirectory(project, mode, architecture, runtime, outputLayout)}"
                    : $"项目 {project.DisplayName} 只输出 DLL，没有可启动的可执行文件。";
                return false;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = exePath,
                    WorkingDirectory = Path.GetDirectoryName(exePath),
                    UseShellExecute = true
                });
                message = $"已启动：{exePath}";
                return true;
            }
            catch (Exception ex)
            {
                message = $"启动失败：{ex.Message}";
                return false;
            }
        }
    }
}
