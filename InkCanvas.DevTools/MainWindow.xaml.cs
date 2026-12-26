using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace InkCanvas.DevTools
{
    public partial class MainWindow : Window
    {
        private readonly BuildRunner _runner;
        private readonly CleanRunner _cleaner;
        private bool _isBuilding;
        private bool _isInitializing;

        public MainWindow()
        {
            InitializeComponent();

            string repoRoot = FindRepositoryRoot();
            _runner = new BuildRunner(repoRoot);
            _cleaner = new CleanRunner(repoRoot);

            _isInitializing = true;
            DevToolsSettings settings = DevToolsSettingsStore.Load();

            foreach (ProjectDefinition project in BuildRunner.Projects)
                ProjectComboBox.Items.Add(project);
            SelectProject(settings.ProjectDirectory);
            SelectComboByTag(ModeComboBox, settings.Mode);
            SelectComboByTag(ArchitectureComboBox, settings.Architecture);
            SelectComboByTag(RuntimeComboBox, settings.RuntimeMode);
            SelectComboByTag(OutputLayoutComboBox, settings.OutputLayout);

            AutoWrapCheckBox.IsChecked = settings.AutoWrap;
            ApplyAutoWrap(settings.AutoWrap);
            Closing += (_, _) => SaveSettings();

            _isInitializing = false;
            UpdateButtonStates();
            UpdateOutputPathText();

            ProjectDefinition selected = GetSelectedProject();
            AppendOutput($"仓库根目录：{repoRoot}\n");
            AppendOutput($"工具运行时：.NET {Environment.Version}  64位={Environment.Is64BitProcess}\n");
            AppendOutput($"当前项目：{selected?.DisplayName}\n");
            AppendOutput($"当前配置：{DescribeBuildOptions()}\n\n");
        }

        private static string FindRepositoryRoot()
        {
            string dir = AppContext.BaseDirectory;
            while (dir != null)
            {
                if (File.Exists(Path.Combine(dir, "Ink Canvas.sln")))
                    return dir;
                dir = Directory.GetParent(dir)?.FullName;
            }
            return Directory.GetCurrentDirectory();
        }

        private void SelectProject(string projectKey)
        {
            string normalized = string.IsNullOrWhiteSpace(projectKey)
                ? null
                : projectKey.Replace('\\', '/');
            ProjectDefinition project = BuildRunner.Projects.FirstOrDefault(item =>
                string.Equals(item.Key, normalized, StringComparison.OrdinalIgnoreCase));
            ProjectComboBox.SelectedItem = project ?? BuildRunner.Projects.FirstOrDefault();
        }

        private static void SelectComboByTag(ComboBox comboBox, string tag)
        {
            for (int i = 0; i < comboBox.Items.Count; i++)
            {
                if (comboBox.Items[i] is ComboBoxItem item &&
                    string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                {
                    comboBox.SelectedIndex = i;
                    return;
                }
            }

            if (comboBox.Items.Count > 0)
                comboBox.SelectedIndex = 0;
        }

        private static string GetSelectedTag(ComboBox comboBox, string fallback)
        {
            return (comboBox.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
        }

        private ProjectDefinition GetSelectedProject()
        {
            return ProjectComboBox.SelectedItem as ProjectDefinition;
        }

        private BuildMode GetSelectedMode()
        {
            string mode = GetSelectedTag(ModeComboBox, nameof(BuildMode.Debug));
            return Enum.TryParse(mode, true, out BuildMode parsed) ? parsed : BuildMode.Debug;
        }

        private BuildArchitecture GetSelectedArchitecture()
        {
            string architecture = GetSelectedTag(ArchitectureComboBox, nameof(BuildArchitecture.X64));
            return Enum.TryParse(architecture, true, out BuildArchitecture parsed)
                ? parsed
                : BuildArchitecture.X64;
        }

        private RuntimeSelection GetSelectedRuntime()
        {
            string runtime = GetSelectedTag(RuntimeComboBox, nameof(RuntimeSelection.FrameworkDependent));
            return Enum.TryParse(runtime, true, out RuntimeSelection parsed)
                ? parsed
                : RuntimeSelection.FrameworkDependent;
        }

        private OutputLayout GetSelectedOutputLayout()
        {
            ProjectDefinition project = GetSelectedProject();
            if (project == null || !_runner.SupportsLauncherLayout(project))
                return OutputLayout.Standard;

            string layout = GetSelectedTag(OutputLayoutComboBox, nameof(OutputLayout.Standard));
            return Enum.TryParse(layout, true, out OutputLayout parsed) ? parsed : OutputLayout.Standard;
        }

        private string DescribeBuildOptions()
        {
            ProjectDefinition project = GetSelectedProject();
            BuildMode mode = GetSelectedMode();
            BuildArchitecture architecture = GetSelectedArchitecture();
            RuntimeSelection runtime = GetSelectedRuntime();
            OutputLayout layout = GetSelectedOutputLayout();
            string layoutName = layout == OutputLayout.LauncherLayout ? "带启动器目录布局" : "普通构建目录";
            string runtimeName = runtime == RuntimeSelection.SelfContained ? "带运行时" : "不带运行时";
            return $"{mode} / {BuildRunner.GetPlatformName(architecture)} / {runtimeName} / {layoutName}"
                   + (project == null ? "" : $" / 目标框架 {_runner.GetTargetFrameworkDirectory(project)}");
        }

        private void AppendOutput(string text)
        {
            OutputTextBox.AppendText(text);
            OutputTextBox.ScrollToEnd();
        }

        private void UpdateOutputPathText()
        {
            ProjectDefinition project = GetSelectedProject();
            if (project == null)
            {
                OutputPathText.Text = "";
                return;
            }

            string path = _runner.GetOutputDirectory(
                project,
                GetSelectedMode(),
                GetSelectedArchitecture(),
                GetSelectedRuntime(),
                GetSelectedOutputLayout());
            OutputPathText.Text = $"输出目录：{path}";
        }

        private void UpdateButtonStates()
        {
            ProjectDefinition project = GetSelectedProject();
            bool canRun = !_isBuilding && (project?.IsExecutable ?? false);
            bool canUseLauncherLayout = !_isBuilding && project != null && _runner.SupportsLauncherLayout(project);

            if (!canUseLauncherLayout && OutputLayoutComboBox.SelectedIndex != 0)
                OutputLayoutComboBox.SelectedIndex = 0;

            BuildButton.IsEnabled = !_isBuilding;
            RunButton.IsEnabled = canRun;
            BuildAndRunButton.IsEnabled = canRun;
            KillButton.IsEnabled = canRun;
            OpenFolderButton.IsEnabled = !_isBuilding && project != null;
            CleanButton.IsEnabled = !_isBuilding;
            ModeComboBox.IsEnabled = !_isBuilding;
            ArchitectureComboBox.IsEnabled = !_isBuilding;
            RuntimeComboBox.IsEnabled = !_isBuilding;
            OutputLayoutComboBox.IsEnabled = canUseLauncherLayout;
            ProjectComboBox.IsEnabled = !_isBuilding;
        }

        private void SetBusy(bool busy)
        {
            _isBuilding = busy;
            UpdateButtonStates();
        }

        private void SaveSettings()
        {
            if (_isInitializing) return;

            DevToolsSettingsStore.Save(new DevToolsSettings
            {
                ProjectDirectory = GetSelectedProject()?.Key,
                Mode = GetSelectedMode().ToString(),
                Architecture = GetSelectedArchitecture().ToString(),
                RuntimeMode = GetSelectedRuntime().ToString(),
                OutputLayout = GetSelectedOutputLayout().ToString(),
                AutoWrap = AutoWrapCheckBox.IsChecked == true
            });
        }

        private void ProjectComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            UpdateButtonStates();
            UpdateOutputPathText();
            if (_runner == null) return;

            ProjectDefinition project = GetSelectedProject();
            if (!_isInitializing && project != null)
                AppendOutput($"---- 已选择项目：{project.DisplayName}\n");
            SaveSettings();
        }

        private void BuildOption_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_runner == null) return;
            UpdateButtonStates();
            UpdateOutputPathText();
            SaveSettings();
        }

        private void KillAndReport(ProjectDefinition project)
        {
            if (project == null || !project.IsExecutable)
            {
                AppendOutput("[杀进程] 当前项目只输出 DLL，无需杀进程。\n");
                return;
            }

            int killed = _runner.KillProjectProcesses(project);
            if (killed > 0)
                AppendOutput($"[杀进程] 已结束 {killed} 个 {project.ProcessName} 进程。\n");
            else
                AppendOutput($"[杀进程] 未发现正在运行的 {project.ProcessName} 进程。\n");
        }

        private async void BuildButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBuilding) return;
            ProjectDefinition project = GetSelectedProject();
            if (project == null) return;

            SetBusy(true);
            try
            {
                BuildMode mode = GetSelectedMode();
                BuildArchitecture architecture = GetSelectedArchitecture();
                RuntimeSelection runtime = GetSelectedRuntime();
                OutputLayout layout = GetSelectedOutputLayout();
                AppendOutput($"========== 开始构建 {project.DisplayName}（{DescribeBuildOptions()}）==========\n");

                if (project.IsExecutable)
                    KillAndReport(project);

                var progress = new Progress<string>(AppendOutput);
                int exitCode = await _runner.RunDotnetAsync(
                    project, mode, architecture, runtime, layout, progress);

                AppendOutput(exitCode == 0
                    ? $"\n[成功] {project.DisplayName} 构建完成。\n"
                    : $"\n[失败] {project.DisplayName} 构建返回码 {exitCode}。\n");
            }
            catch (Exception ex)
            {
                AppendOutput($"\n[异常] {ex.Message}\n");
            }
            finally
            {
                SetBusy(false);
                UpdateOutputPathText();
            }
        }

        private void RunButton_Click(object sender, RoutedEventArgs e)
        {
            ProjectDefinition project = GetSelectedProject();
            if (project == null) return;

            AppendOutput($"========== 运行 {project.DisplayName}（{DescribeBuildOptions()}）==========\n");
            if (_runner.TryLaunch(
                    project,
                    GetSelectedMode(),
                    GetSelectedArchitecture(),
                    GetSelectedRuntime(),
                    GetSelectedOutputLayout(),
                    out string message))
                AppendOutput($"[成功] {message}\n\n");
            else
                AppendOutput($"[失败] {message}\n\n");
        }

        private async void BuildAndRunButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBuilding) return;
            ProjectDefinition project = GetSelectedProject();
            if (project == null) return;

            SetBusy(true);
            try
            {
                BuildMode mode = GetSelectedMode();
                BuildArchitecture architecture = GetSelectedArchitecture();
                RuntimeSelection runtime = GetSelectedRuntime();
                OutputLayout layout = GetSelectedOutputLayout();
                AppendOutput($"========== 构建并运行 {project.DisplayName}（{DescribeBuildOptions()}）==========\n");

                if (project.IsExecutable)
                    KillAndReport(project);

                var progress = new Progress<string>(AppendOutput);
                int exitCode = await _runner.RunDotnetAsync(
                    project, mode, architecture, runtime, layout, progress);
                if (exitCode != 0)
                {
                    AppendOutput($"\n[失败] 构建返回码 {exitCode}，跳过运行。\n");
                    return;
                }

                AppendOutput("\n[成功] 构建完成，正在启动...\n");
                if (_runner.TryLaunch(project, mode, architecture, runtime, layout, out string message))
                    AppendOutput($"[成功] {message}\n\n");
                else
                    AppendOutput($"[失败] {message}\n\n");
            }
            catch (Exception ex)
            {
                AppendOutput($"\n[异常] {ex.Message}\n");
            }
            finally
            {
                SetBusy(false);
                UpdateOutputPathText();
            }
        }

        private void KillButton_Click(object sender, RoutedEventArgs e)
        {
            ProjectDefinition project = GetSelectedProject();
            if (project == null) return;

            AppendOutput("========== 杀进程 ==========\n");
            KillAndReport(project);
            AppendOutput("\n");
        }

        private void OpenFolderButton_Click(object sender, RoutedEventArgs e)
        {
            ProjectDefinition project = GetSelectedProject();
            if (project == null) return;

            string directory = _runner.GetOutputDirectory(
                project,
                GetSelectedMode(),
                GetSelectedArchitecture(),
                GetSelectedRuntime(),
                GetSelectedOutputLayout());
            if (!Directory.Exists(directory))
            {
                AppendOutput($"[提示] 输出目录尚不存在：{directory}\n\n");
                return;
            }

            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = directory,
                    UseShellExecute = true
                });
                AppendOutput($"[打开] {directory}\n\n");
            }
            catch (Exception ex)
            {
                AppendOutput($"[失败] 无法打开输出目录：{ex.Message}\n\n");
            }
        }

        private async void CleanButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isBuilding) return;

            SetBusy(true);
            try
            {
                AppendOutput("========== 清理所有 bin/obj ==========\n");

                var progress = new Progress<string>(AppendOutput);
                CleanScanResult scan = await Task.Run(() => _cleaner.Scan());

                foreach (string skipped in scan.SkippedPaths)
                    AppendOutput($"[跳过] {skipped}（本工具正在运行，产物被占用）\n");

                if (scan.Targets.Count == 0)
                {
                    AppendOutput("[完成] 未找到需要清理的 bin/obj 目录。\n\n");
                    return;
                }

                AppendOutput($"[扫描] 找到 {scan.Targets.Count} 个目录，共 {CleanRunner.FormatBytes(scan.TotalBytes)}。\n");

                const int previewLimit = 10;
                string preview = string.Join("\n", scan.Targets.Take(previewLimit).Select(t => "  " + t.RelativePath));
                if (scan.Targets.Count > previewLimit)
                    preview += $"\n  ……（其余 {scan.Targets.Count - previewLimit} 个）";

                MessageBoxResult result = MessageBox.Show(
                    this,
                    $"将删除以下 {scan.Targets.Count} 个构建产物目录（共 {CleanRunner.FormatBytes(scan.TotalBytes)}）：\n\n{preview}\n\n"
                        + "提示：正在运行的程序（如主程序、MagHost）会锁住 bin 目录，请先结束相关进程。\n"
                        + "此操作不可撤销，是否继续？",
                    "删除所有 bin/obj",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning,
                    MessageBoxResult.No);

                if (result != MessageBoxResult.Yes)
                {
                    AppendOutput("[取消] 已取消清理。\n\n");
                    return;
                }

                CleanSummary summary = await Task.Run(() => _cleaner.Delete(scan.Targets, progress));

                AppendOutput($"\n[完成] 删除 {summary.DeletedCount} 个目录，释放 {CleanRunner.FormatBytes(summary.DeletedBytes)}，失败 {summary.FailedCount} 个，用时 {summary.Elapsed.TotalSeconds:0.0} 秒。\n");

                if (summary.FailedCount > 0)
                {
                    AppendOutput("[提示] 失败目录通常被正在运行的程序占用，请先结束相关进程后重试。\n");
                    foreach (string failure in summary.Failures.Take(10))
                        AppendOutput($"  - {failure}\n");
                }

                AppendOutput("\n");
            }
            catch (Exception ex)
            {
                AppendOutput($"\n[异常] {ex.Message}\n\n");
            }
            finally
            {
                SetBusy(false);
            }
        }

        private void AutoWrapCheckBox_Changed(object sender, RoutedEventArgs e)
        {
            if (OutputTextBox == null) return;
            ApplyAutoWrap(AutoWrapCheckBox.IsChecked == true);
            SaveSettings();
        }

        private void ApplyAutoWrap(bool wrap)
        {
            if (OutputTextBox == null) return;
            OutputTextBox.TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap;
            OutputTextBox.HorizontalScrollBarVisibility = wrap
                ? ScrollBarVisibility.Disabled
                : ScrollBarVisibility.Auto;
        }
    }
}
