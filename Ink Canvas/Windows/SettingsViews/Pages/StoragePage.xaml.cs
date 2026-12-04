using Ink_Canvas.Helpers;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using MessageBox = System.Windows.MessageBox;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class StoragePage : SettingsPageBase
    {
        // 已知子目录定义。其余顶层文件归入“核心文件”或“其他”。
        private static readonly string[] LogDirs = { "Logs", "Crashes" };
        private static readonly string[] InkDirs = { "Saves" };
        private static readonly string[] BackupDirs = { "Backups" };
        private static readonly string[] CustomDirs = { "icons", "backgrounds" };
        private static readonly string[] PluginDirs = { "Plugins", "PluginPackages", "PluginConfigs", "PluginMarketCache", "PluginLogs" };
        private static readonly string[] UpdateDirs = { "AutoUpdate" };
        private static readonly string[] ThemeDirs = { "FloatingBarThemes" };
        // 视为核心文件的目录（配置 / ppt-agent 联动组件 / 自动化工作流 / .NET 运行时等）
        private static readonly string[] ConfigDirs = { "Configs", "ppt-agent", "Automations", "runtimes" };

        // 视为核心文件的扩展名(位于应用根目录下)
        private static readonly string[] CoreFileExtensions =
        {
            ".exe", ".dll", ".json", ".enc", ".dat", ".config", ".pdb",
            ".xml", ".manifest", ".runtimeconfig.json", ".deps.json"
        };

        private long _coreSize, _logsSize, _inkSize, _backupsSize,
                     _customSize, _pluginsSize, _updateSize, _otherSize,
                     _themeSize;
        private bool _refreshing;
        private CancellationTokenSource _scanCancellation;

        public StoragePage()
        {
            InitializeComponent();
            Loaded += StoragePage_Loaded;
            Unloaded += (_, _) => _scanCancellation?.Cancel();
        }

        private async void StoragePage_Loaded(object sender, RoutedEventArgs e)
        {
            await RefreshAsync();
        }

        private void BtnRefresh_Click(object sender, RoutedEventArgs e)
        {
            _ = RefreshAsync();
        }

        private void BtnOpenAppFolder_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = App.RootPath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"打开应用目录失败: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        private async Task RefreshAsync()
        {
            if (_refreshing) return;
            _refreshing = true;
            using var cancellation = new CancellationTokenSource();
            _scanCancellation = cancellation;
            SetAllSizesText(LocalizationHelper.GetString("Storage_Calculating"));
            try
            {
                await Task.Run(() => CalculateSizes(cancellation.Token));
                if (IsLoaded && !cancellation.IsCancellationRequested) UpdateUI();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"计算存储占用失败: {ex.Message}", LogHelper.LogType.Error);
                if (IsLoaded) SetAllSizesText(LocalizationHelper.GetString("Storage_CalculateFailed"));
            }
            finally
            {
                _scanCancellation = null;
                _refreshing = false;
                if (cancellation.IsCancellationRequested && IsLoaded) _ = RefreshAsync();
            }
        }

        private void CalculateSizes(CancellationToken cancellationToken)
        {
            _coreSize = _logsSize = _inkSize = _backupsSize =
                _customSize = _pluginsSize = _updateSize = _otherSize = _themeSize = 0;

            string root = App.RootPath;
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) return;

            // 顶层目录归类
            foreach (var dir in SafeEnumerateDirectories(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string name = Path.GetFileName(dir);
                long size = GetDirectorySize(dir, cancellationToken);

                if (LogDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _logsSize += size;
                else if (InkDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _inkSize += size;
                else if (BackupDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _backupsSize += size;
                else if (CustomDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _customSize += size;
                else if (PluginDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _pluginsSize += size;
                else if (ThemeDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _themeSize += size;
                else if (UpdateDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _updateSize += size;
                else if (ConfigDirs.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
                    _coreSize += size;
                else
                    _otherSize += size;
            }

            // 顶层文件按扩展名归类
            foreach (var file in SafeEnumerateFiles(root))
            {
                cancellationToken.ThrowIfCancellationRequested();
                long size = SafeFileLength(file);
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (CoreFileExtensions.Contains(ext))
                    _coreSize += size;
                else
                    _otherSize += size;
            }
        }

        private void UpdateUI()
        {
            long total = _coreSize + _logsSize + _inkSize + _backupsSize
                       + _customSize + _pluginsSize + _updateSize + _otherSize + _themeSize;

            TotalSizeTextBlock.Text = FormatSize(total);

            CoreSizeText.Text = FormatSize(_coreSize);
            LogsSizeText.Text = FormatSize(_logsSize);
            InkSizeText.Text = FormatSize(_inkSize);
            BackupsSizeText.Text = FormatSize(_backupsSize);
            CustomSizeText.Text = FormatSize(_customSize);
            PluginsSizeText.Text = FormatSize(_pluginsSize);
            UpdateSizeText.Text = FormatSize(_updateSize);
            OtherSizeText.Text = FormatSize(_otherSize);
            ThemeSizeText.Text = FormatSize(_themeSize);

            // 更新柱状图列宽
            if (total > 0)
            {
                BarCoreCol.Width = new GridLength(_coreSize, GridUnitType.Star);
                BarLogsCol.Width = new GridLength(_logsSize, GridUnitType.Star);
                BarInkCol.Width = new GridLength(_inkSize, GridUnitType.Star);
                BarBackupsCol.Width = new GridLength(_backupsSize, GridUnitType.Star);
                BarCustomCol.Width = new GridLength(_customSize, GridUnitType.Star);
                BarPluginsCol.Width = new GridLength(_pluginsSize, GridUnitType.Star);
                BarUpdateCol.Width = new GridLength(_updateSize, GridUnitType.Star);
                BarOtherCol.Width = new GridLength(_otherSize, GridUnitType.Star);
                BarThemeCol.Width = new GridLength(_themeSize, GridUnitType.Star);
            }
            else
            {
                BarCoreCol.Width = BarLogsCol.Width = BarInkCol.Width =
                    BarBackupsCol.Width = BarCustomCol.Width =
                    BarPluginsCol.Width = BarUpdateCol.Width =
                    BarOtherCol.Width = BarThemeCol.Width =
                    new GridLength(0, GridUnitType.Star);
            }

            // 占磁盘比例
            try
            {
                var driveLetter = Path.GetPathRoot(App.RootPath);
                if (!string.IsNullOrEmpty(driveLetter))
                {
                    var drive = new DriveInfo(driveLetter);
                    if (drive.IsReady && drive.TotalSize > 0)
                    {
                        double pct = (double)total / drive.TotalSize * 100.0;
                        DiskPercentTextBlock.Text = pct < 0.01 ? "<0.01 %" : $"{pct:0.##} %";
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Settings] 统计存储占用时读取磁盘容量失败: {ex.Message}", LogHelper.LogType.Info);
            }
            DiskPercentTextBlock.Text = "—";
        }

        private void SetAllSizesText(string text)
        {
            TotalSizeTextBlock.Text = text;
            CoreSizeText.Text = text;
            LogsSizeText.Text = text;
            InkSizeText.Text = text;
            BackupsSizeText.Text = text;
            CustomSizeText.Text = text;
            PluginsSizeText.Text = text;
            UpdateSizeText.Text = text;
            OtherSizeText.Text = text;
            ThemeSizeText.Text = text;
        }

        #region 清理操作

        private void BtnCleanLogs_Click(object sender, RoutedEventArgs e)
        {
            CleanWithConfirm(LocalizationHelper.GetString("Storage_Logs_Header"), LogDirs, keepRoot: true);
        }

        private void BtnCleanInk_Click(object sender, RoutedEventArgs e)
        {
            CleanWithConfirm(LocalizationHelper.GetString("Storage_Ink_Header"), InkDirs, keepRoot: true);
        }

        private void BtnCleanBackups_Click(object sender, RoutedEventArgs e)
        {
            CleanWithConfirm(LocalizationHelper.GetString("Storage_Backups_Header"), BackupDirs, keepRoot: true);
        }

        private void BtnCleanUpdate_Click(object sender, RoutedEventArgs e)
        {
            CleanWithConfirm(LocalizationHelper.GetString("Storage_Update_Header"), UpdateDirs, keepRoot: true);
        }

        private void BtnCleanTheme_Click(object sender, RoutedEventArgs e)
        {
            CleanWithConfirm(LocalizationHelper.GetString("Storage_Theme_Header"), ThemeDirs, keepRoot: true);
        }

        private async void CleanWithConfirm(string displayName, string[] subDirs, bool keepRoot)
        {
            var result = MessageBoxHelper.Show(
                this,
                string.Format(LocalizationHelper.GetString("Storage_Confirm_Body"), displayName).Replace("\\n", "\n"),
                LocalizationHelper.GetString("Storage_Confirm_Title"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (result != MessageBoxResult.OK) return;

            var second = MessageBoxHelper.Show(
                this,
                string.Format(LocalizationHelper.GetString("Storage_Confirm_Second_Body"), displayName),
                LocalizationHelper.GetString("Storage_Confirm_Second_Title"),
                MessageBoxButton.OKCancel,
                MessageBoxImage.Warning);
            if (second != MessageBoxResult.OK) return;

            try
            {
                await Task.Run(() =>
                {
                    foreach (var sub in subDirs)
                    {
                        string path = Path.Combine(App.RootPath, sub);
                        if (!Directory.Exists(path)) continue;

                        if (keepRoot)
                        {
                            foreach (var file in SafeEnumerateFiles(path, recursive: true))
                                TryDeleteFile(file);
                            foreach (var dir in SafeEnumerateDirectories(path).Reverse())
                                TryDeleteDirectory(dir);
                        }
                        else
                        {
                            TryDeleteDirectory(path);
                        }
                    }
                });
                LogHelper.WriteLogToFile($"已清理「{displayName}」分类");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"清理「{displayName}」失败: {ex.Message}", LogHelper.LogType.Error);
                MessageBoxHelper.Show(
                    this,
                    string.Format(LocalizationHelper.GetString("Storage_CleanFailed"), ex.Message),
                    LocalizationHelper.GetString("Storage_Confirm_Title"),
                    MessageBoxButton.OK, MessageBoxImage.Error);
            }

            await RefreshAsync();
        }

        #endregion

        #region 工具方法

        private static long GetDirectorySize(string path, CancellationToken cancellationToken)
        {
            long total = 0;
            try
            {
                foreach (var file in SafeEnumerateFiles(path, recursive: true))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    total += SafeFileLength(file);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                LogStorageDiagException($"统计目录占用 {Path.GetFileName(path)} 失败", ex);
            }
            return total;
        }

        private static System.Collections.Generic.IEnumerable<string> SafeEnumerateDirectories(string path)
        {
            try { return Directory.EnumerateDirectories(path, "*", new EnumerationOptions
                { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }); }
            catch (Exception ex)
            {
                LogStorageDiagException($"枚举目录 {Path.GetFileName(path)} 失败", ex);
                return System.Linq.Enumerable.Empty<string>();
            }
        }

        private static System.Collections.Generic.IEnumerable<string> SafeEnumerateFiles(string path, bool recursive = false)
        {
            try
            {
                return Directory.EnumerateFiles(path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = recursive, IgnoreInaccessible = true,
                    AttributesToSkip = FileAttributes.ReparsePoint
                });
            }
            catch (Exception ex)
            {
                LogStorageDiagException($"枚举文件 {Path.GetFileName(path)} 失败", ex);
                return System.Linq.Enumerable.Empty<string>();
            }
        }

        private static long SafeFileLength(string path)
        {
            try { return new FileInfo(path).Length; }
            catch (Exception ex)
            {
                LogStorageDiagException($"读取文件长度 {Path.GetFileName(path)} 失败", ex);
                return 0;
            }
        }

        private static void TryDeleteFile(string path)
        {
            try { File.Delete(path); }
            catch (Exception ex)
            {
                LogStorageDiagException($"删除文件 {Path.GetFileName(path)} 失败", ex);
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try { Directory.Delete(path, true); }
            catch (Exception ex)
            {
                LogStorageDiagException($"删除目录 {Path.GetFileName(path)} 失败", ex);
            }
        }

        // 上述遍历/删除辅助方法对磁盘上每个文件调用一次，坏设备（掉盘、权限拒绝、文件被占）
        // 下会连续抛成千上万次，直接写日志会瞬间刷爆 5MB 日志并触发 LogHelper 清空整个
        // Logs 目录把现场证据一起清掉，因此统一节流：只记第 1 次和每 100 次。
        private static int _storageDiagCount;

        private static void LogStorageDiagException(string what, Exception ex)
        {
            var n = System.Threading.Interlocked.Increment(ref _storageDiagCount);
            if (n == 1 || n % 100 == 0)
            {
                LogHelper.WriteLogToFile(
                    $"[Settings] 存储清理/统计时 {what}（累计 {n} 次）: {ex.Message}",
                    LogHelper.LogType.Info);
            }
        }

        private static string FormatSize(long bytes)
        {
            if (bytes <= 0) return "0 B";
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double size = bytes;
            int u = 0;
            while (size >= 1024 && u < units.Length - 1)
            {
                size /= 1024;
                u++;
            }
            return u == 0 ? $"{(long)size} {units[u]}" : $"{size:0.##} {units[u]}";
        }

        #endregion
    }
}
