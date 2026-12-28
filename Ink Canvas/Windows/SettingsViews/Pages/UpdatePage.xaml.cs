using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;
using MessageBox = System.Windows.MessageBox;
using ContentDialog = Ink_Canvas.Windows.SettingsViews.Handy.ContentDialog;
using ContentDialogResult = Ink_Canvas.Windows.SettingsViews.Handy.ContentDialogResult;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class UpdatePage : SettingsPageBase
    {
        private const int RollbackCancelled = -1;
        private const int RollbackNeverAutoUpdate = -2;

        private enum UpdateUiState
        {
            Idle,
            Checking,
            UpdateAvailable,
            Downloading,
            Downloaded,
            NetworkError
        }

        private class VersionItem
        {
            public string Version { get; set; }
            public string DownloadUrl { get; set; }
            public string ReleaseNotes { get; set; }
        }

        private sealed class InstalledVersionItem
        {
            public string Version { get; set; }
            public string DirectoryPath { get; set; }
            public string DisplayText { get; set; }
            public long SizeBytes { get; set; }
            public bool IsActive { get; set; }
            public bool IsCurrentProcess { get; set; }
            public bool IsPendingTarget { get; set; }
        }

        private sealed class InstalledVersionSnapshot
        {
            public IReadOnlyList<InstalledAppVersion> Versions { get; set; }
            public InstalledVersionCleanupPlan CleanupPlan { get; set; }
        }

        private bool _isLoaded;
        private bool _isChangingUpdateChannelInternally;
        private bool _isChangingUpdatePackageArchInternally;
        private bool _isChangingUpdatePackageRuntimeInternally;
        private bool _isChangingUpdatePackageDotNetVersionInternally;
        private bool _isChangingRetainedVersionsInternally;
        private bool _isLoadingInstalledVersions;
        private bool _isSwitchingLocalVersion;
        private bool _isCleaningOldVersions;
        private int _cleanupCandidateCount;

        private UpdateUiState _state = UpdateUiState.Idle;
        private string _remoteVersion;
        private AutoUpdateHelper.UpdateLineGroup _remoteLineGroup;
        private string _remoteReleaseNotes;

        private List<VersionItem> _versionList = new List<VersionItem>();
        private VersionItem _selectedHistoricalItem;
        private bool _isHistoryLoaded;
        private List<InstalledVersionItem> _installedVersionList = new List<InstalledVersionItem>();
        private InstalledVersionItem _selectedInstalledVersion;

        public UpdatePage()
        {
            InitializeComponent();
            InitializeRetainedVersionsComboBox();
            UpdateInstalledCurrentVersionText();
            UpdateCurrentBuildInfo();
            Loaded += UpdatePage_Loaded;
        }

        private void UpdateCurrentBuildInfo()
        {
            string arch = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? UpdateStrings.Update_PackageArch_Arm64
                : Environment.Is64BitProcess
                    ? UpdateStrings.Update_PackageArch_X64
                    : UpdateStrings.Update_PackageArch_X86;
            string dotnet = Environment.Version.Major >= 10
                ? UpdateStrings.Update_PackageDotNet_Net10
                : UpdateStrings.Update_PackageDotNet_Net6;
            string runtime = UpdateStrings.Update_PackageRuntime_FrameworkDependent;
            CurrentBuildInfoText.Text = $"{arch} · {dotnet} · {runtime}";
        }

        private async void UpdatePage_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettings();
            _isLoaded = true;

            // 复用启动时自动检查的结果，避免二次检查
            var mainWindow = Application.Current.MainWindow as MainWindow;
            if (mainWindow != null && !string.IsNullOrEmpty(mainWindow.AvailableLatestVersion))
            {
                _remoteVersion = mainWindow.AvailableLatestVersion;
                _remoteLineGroup = mainWindow.AvailableLatestLineGroup;
                _remoteReleaseNotes = mainWindow.AvailableLatestReleaseNotes;

                try
                {
                    var statusFile = AutoUpdateHelper.GetUpdateDownloadStatusFilePath(_remoteVersion);
                    if (System.IO.File.Exists(statusFile) &&
                        System.IO.File.ReadAllText(statusFile).Trim().ToLower() == "true")
                    {
                        ApplyState(UpdateUiState.Downloaded);
                    }
                    else
                    {
                        ApplyState(UpdateUiState.UpdateAvailable);
                    }
                }
                catch
                {
                    ApplyState(UpdateUiState.UpdateAvailable);
                }

                if (!string.IsNullOrEmpty(_remoteReleaseNotes))
                    ChangelogViewer.Markdown = _remoteReleaseNotes;
                else
                    ChangelogViewer.Markdown = UpdateStrings.Changelog_SwitchHint;
                return;
            }

            // 没有缓存的检查结果时，仅展示空白；不主动联网，避免打开页面就触发请求
            ApplyState(UpdateUiState.Idle);
            ChangelogViewer.Markdown = UpdateStrings.Changelog_ClickHint;
            await System.Threading.Tasks.Task.CompletedTask;
        }

        #region 更新设置加载

        private void LoadSettings()
        {
            _isLoaded = false;

            try
            {
                var settings = SettingsManager.Settings;
                if (settings.Startup != null)
                {
                    CardAutoUpdate.IsOn = settings.Startup.IsAutoUpdate;
                    CardSilentUpdate.IsOn = settings.Startup.IsAutoUpdateWithSilence;
                    CardSmartUpdate.IsOn = settings.Startup.IsSmartUpdate;

                    AutoUpdateWithSilenceTimeComboBox.InitializeAutoUpdateWithSilenceTimeComboBoxOptions(
                        AutoUpdateWithSilenceStartTimeComboBox, AutoUpdateWithSilenceEndTimeComboBox);
                    AutoUpdateWithSilenceStartTimeComboBox.SelectedItem = settings.Startup.AutoUpdateWithSilenceStartTime;
                    AutoUpdateWithSilenceEndTimeComboBox.SelectedItem = settings.Startup.AutoUpdateWithSilenceEndTime;

                    foreach (var item in UpdateChannelSelector.Items)
                    {
                        if (item is ComboBoxItem cbi && cbi.Tag != null &&
                            string.Equals(cbi.Tag.ToString(), settings.Startup.UpdateChannel.ToString(), StringComparison.OrdinalIgnoreCase))
                        {
                            UpdateChannelSelector.SelectedItem = cbi;
                            break;
                        }
                    }

                    _isChangingUpdatePackageDotNetVersionInternally = true;
                    try
                    {
                        string wantTag = settings.Startup.UpdatePackageDotNetVersion == UpdatePackageDotNetVersion.Net6 ? "Net6"
                            : settings.Startup.UpdatePackageDotNetVersion == UpdatePackageDotNetVersion.Net10 ? "Net10"
                            : "Auto";
                        foreach (var item in UpdatePackageDotNetVersionSelector.Items)
                        {
                            if (item is ComboBoxItem cbi && cbi.Tag != null &&
                                string.Equals(cbi.Tag.ToString(), wantTag, StringComparison.OrdinalIgnoreCase))
                            {
                                UpdatePackageDotNetVersionSelector.SelectedItem = cbi;
                                break;
                            }
                        }
                    }
                    finally
                    {
                        _isChangingUpdatePackageDotNetVersionInternally = false;
                    }

                    _isChangingUpdatePackageArchInternally = true;
                    try
                    {
                        string wantTag = settings.Startup.UpdatePackageArchitecture == UpdatePackageArchitecture.X64 ? "X64"
                            : settings.Startup.UpdatePackageArchitecture == UpdatePackageArchitecture.X86 ? "X86"
                            : settings.Startup.UpdatePackageArchitecture == UpdatePackageArchitecture.Arm64 ? "Arm64"
                            : "Auto";
                        foreach (var item in UpdatePackageArchitectureSelector.Items)
                        {
                            if (item is ComboBoxItem cbi && cbi.Tag != null &&
                                string.Equals(cbi.Tag.ToString(), wantTag, StringComparison.OrdinalIgnoreCase))
                            {
                                UpdatePackageArchitectureSelector.SelectedItem = cbi;
                                break;
                            }
                        }
                    }
                    finally
                    {
                        _isChangingUpdatePackageArchInternally = false;
                    }

                    _isChangingUpdatePackageRuntimeInternally = true;
                    try
                    {
                        string wantRuntimeTag = settings.Startup.UpdatePackageRuntime == UpdatePackageRuntime.SelfContained
                            ? "SelfContained"
                            : settings.Startup.UpdatePackageRuntime == UpdatePackageRuntime.FrameworkDependent
                                ? "FrameworkDependent"
                                : "Auto";
                        foreach (var item in UpdatePackageRuntimeSelector.Items)
                        {
                            if (item is ComboBoxItem cbi && cbi.Tag != null &&
                                string.Equals(cbi.Tag.ToString(), wantRuntimeTag, StringComparison.OrdinalIgnoreCase))
                            {
                                UpdatePackageRuntimeSelector.SelectedItem = cbi;
                                break;
                            }
                        }
                    }
                    finally
                    {
                        _isChangingUpdatePackageRuntimeInternally = false;
                    }

                    SelectRetainedVersionsValue(settings.Startup.MaxRetainedOldVersions);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"加载更新设置时出错: {ex.Message}");
            }

            UpdateInstalledCurrentVersionText();
            UpdateRuntimeSelectorVisibility();
            _isLoaded = true;
        }

        private void UpdateRuntimeSelectorVisibility()
        {
            bool usesNet6Packages = string.Equals(AutoUpdateHelper.GetUpdateBranch(), "net6", StringComparison.OrdinalIgnoreCase);
            CardUpdatePackageRuntime.Visibility = usesNet6Packages ? Visibility.Visible : Visibility.Collapsed;
        }

        #endregion

        #region 自动更新事件处理

        private void ToggleSwitchIsAutoUpdate_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            try
            {
                bool newState = CardAutoUpdate.IsOn;
                SettingsManager.Settings.Startup.IsAutoUpdate = newState;

                if (!newState)
                {
                    SettingsManager.Settings.Startup.IsAutoUpdateWithSilence = false;
                    CardSilentUpdate.IsOn = false;
                }

                SettingsManager.SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"设置自动更新时出错: {ex.Message}");
            }
        }

        private void ToggleSwitchIsAutoUpdateWithSilence_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            try
            {
                SettingsManager.Settings.Startup.IsAutoUpdateWithSilence = CardSilentUpdate.IsOn;
                SettingsManager.SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"设置静默更新时出错: {ex.Message}");
            }
        }

        private void ToggleSwitchIsSmartUpdate_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            try
            {
                SettingsManager.Settings.Startup.IsSmartUpdate = CardSmartUpdate.IsOn;
                SettingsManager.SaveSettingsToFile();
                LogHelper.WriteLogToFile($"Settings | Smart update: {CardSmartUpdate.IsOn}");

                if (SettingsManager.Settings.Startup.IsAutoUpdate)
                {
                    SettingsActionHub.OnSmartUpdateChanged();
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"设置智慧更新时出错: {ex.Message}");
            }
        }

        private void AutoUpdateWithSilenceStartTimeComboBox_SelectionChanged(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            try
            {
                SettingsManager.Settings.Startup.AutoUpdateWithSilenceStartTime =
                    (string)AutoUpdateWithSilenceStartTimeComboBox.SelectedItem;
                SettingsManager.SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"设置静默更新开始时间时出错: {ex.Message}");
            }
        }

        private void AutoUpdateWithSilenceEndTimeComboBox_SelectionChanged(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            try
            {
                SettingsManager.Settings.Startup.AutoUpdateWithSilenceEndTime =
                    (string)AutoUpdateWithSilenceEndTimeComboBox.SelectedItem;
                SettingsManager.SaveSettingsToFile();
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"设置静默更新结束时间时出错: {ex.Message}");
            }
        }

        #endregion

        #region 更新通道和架构事件处理

        private void UpdatePackageDotNetVersionSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (_isChangingUpdatePackageDotNetVersionInternally) return;
            if (!(UpdatePackageDotNetVersionSelector.SelectedItem is ComboBoxItem cbi) || cbi.Tag == null) return;

            var newVersion = string.Equals(cbi.Tag.ToString(), "Net6", StringComparison.OrdinalIgnoreCase)
                ? UpdatePackageDotNetVersion.Net6
                : string.Equals(cbi.Tag.ToString(), "Net10", StringComparison.OrdinalIgnoreCase)
                    ? UpdatePackageDotNetVersion.Net10
                    : UpdatePackageDotNetVersion.Auto;

            if (SettingsManager.Settings.Startup.UpdatePackageDotNetVersion == newVersion)
                return;

            SettingsManager.Settings.Startup.UpdatePackageDotNetVersion = newVersion;
            SettingsManager.SaveSettingsToFile();
            AutoUpdateHelper.InvalidateOrderedGroupsCache();
            UpdateRuntimeSelectorVisibility();
            LogHelper.WriteLogToFile($"Settings | Update package dotnet version: {newVersion}");
        }

        private void UpdatePackageArchitectureSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (_isChangingUpdatePackageArchInternally) return;
            if (!(UpdatePackageArchitectureSelector.SelectedItem is ComboBoxItem cbi) || cbi.Tag == null) return;

            var newArch = Enum.TryParse(cbi.Tag.ToString(), true, out UpdatePackageArchitecture parsedArchitecture)
                ? parsedArchitecture
                : UpdatePackageArchitecture.Auto;

            if (SettingsManager.Settings.Startup.UpdatePackageArchitecture == newArch)
                return;

            SettingsManager.Settings.Startup.UpdatePackageArchitecture = newArch;
            SettingsManager.SaveSettingsToFile();
            LogHelper.WriteLogToFile($"Settings | Update package architecture: {newArch}");
        }

        private void UpdatePackageRuntimeSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (_isChangingUpdatePackageRuntimeInternally) return;
            if (!(UpdatePackageRuntimeSelector.SelectedItem is ComboBoxItem cbi) || cbi.Tag == null) return;

            var newRuntime = string.Equals(cbi.Tag.ToString(), "SelfContained", StringComparison.OrdinalIgnoreCase)
                ? UpdatePackageRuntime.SelfContained
                : string.Equals(cbi.Tag.ToString(), "FrameworkDependent", StringComparison.OrdinalIgnoreCase)
                    ? UpdatePackageRuntime.FrameworkDependent
                    : UpdatePackageRuntime.Auto;

            if (SettingsManager.Settings.Startup.UpdatePackageRuntime == newRuntime)
                return;

            SettingsManager.Settings.Startup.UpdatePackageRuntime = newRuntime;
            SettingsManager.SaveSettingsToFile();
            LogHelper.WriteLogToFile($"Settings | Update package runtime: {newRuntime}");
        }

        private async void UpdateChannelSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (_isChangingUpdateChannelInternally) return;
            if (!(UpdateChannelSelector.SelectedItem is ComboBoxItem cbi) || cbi.Tag == null) return;

            var oldChannel = SettingsManager.Settings.Startup.UpdateChannel;
            string channel = cbi.Tag.ToString();
            UpdateChannel newChannel = channel == "Beta" ? UpdateChannel.Beta
                : channel == "Preview" ? UpdateChannel.Preview
                : UpdateChannel.Release;

            if (SettingsManager.Settings.Startup.UpdateChannel == newChannel)
                return;

            bool isTestChannel = newChannel == UpdateChannel.Preview || newChannel == UpdateChannel.Beta;

            if (isTestChannel && !SettingsManager.Settings.Startup.HasAcceptedTelemetryPrivacy)
            {
                MessageBoxHelper.Show(this,
                    UpdateStrings.Channel_PrivacyRequired,
                    UpdateStrings.Channel_PrivacyRequiredTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);

                SettingsManager.Settings.Startup.UpdateChannel = oldChannel;
                RevertChannelSelection(oldChannel);
                SettingsManager.SaveSettingsToFile();
                LogHelper.WriteLogToFile("Settings | User not accepted privacy, reverted update channel");
                return;
            }

            if (isTestChannel && SettingsManager.Settings.Startup.TelemetryUploadLevel == TelemetryUploadLevel.None)
            {
                var result = MessageBoxHelper.Show(this,
                    UpdateStrings.Channel_TelemetryRequired,
                    UpdateStrings.Channel_TelemetryRequiredTitle,
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result == MessageBoxResult.Yes)
                {
                    SettingsManager.Settings.Startup.TelemetryUploadLevel = TelemetryUploadLevel.Basic;
                    SettingsManager.SaveSettingsToFile();
                    LogHelper.WriteLogToFile("Settings | Telemetry enabled (Basic) for preview/beta update channel");
                }
                else
                {
                    SettingsManager.Settings.Startup.UpdateChannel = oldChannel;
                    RevertChannelSelection(oldChannel);
                    SettingsManager.SaveSettingsToFile();
                    LogHelper.WriteLogToFile("Settings | User declined telemetry, reverted update channel");
                    return;
                }
            }

            SettingsManager.Settings.Startup.UpdateChannel = newChannel;
            DeviceIdentifier.UpdateUsageChannel(newChannel);
            LogHelper.WriteLogToFile($"Settings | Update channel changed to {SettingsManager.Settings.Startup.UpdateChannel}");
            SettingsManager.SaveSettingsToFile();

            // 通道切换后强制刷新更新日志和历史版本缓存
            _isHistoryLoaded = false;
            _versionList.Clear();
            VersionComboBox.ItemsSource = null;
            ReleaseNotesViewer.Markdown = "";
            await LoadChangelogAsync();

            if (SettingsManager.Settings.Startup.IsAutoUpdate)
            {
                LogHelper.WriteLogToFile($"AutoUpdate | Channel changed to {newChannel}, performing immediate update check");

                SettingsActionHub.OnUpdateChannelChanged();
            }
        }

        private void RevertChannelSelection(UpdateChannel targetChannel)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                _isChangingUpdateChannelInternally = true;
                try
                {
                    string targetTag = targetChannel.ToString();
                    foreach (var item in UpdateChannelSelector.Items)
                    {
                        if (item is ComboBoxItem cbi && cbi.Tag != null &&
                            string.Equals(cbi.Tag.ToString(), targetTag, StringComparison.OrdinalIgnoreCase))
                        {
                            UpdateChannelSelector.SelectedItem = cbi;
                            break;
                        }
                    }
                }
                finally
                {
                    _isChangingUpdateChannelInternally = false;
                }
            }), DispatcherPriority.Normal);
        }

        #endregion

        #region 更新状态机

        private void ApplyState(UpdateUiState state, string customSubtitle = null)
        {
            _state = state;

            CompletedStatusGlyph.Visibility = state == UpdateUiState.Idle ? Visibility.Visible : Visibility.Collapsed;
            StatusIcon.Visibility = state == UpdateUiState.Idle ? Visibility.Collapsed : Visibility.Visible;

            CheckUpdateButton.Visibility = Visibility.Collapsed;
            UpdateNowButton.Visibility = Visibility.Collapsed;
            UpdateLaterButton.Visibility = Visibility.Collapsed;
            SkipVersionButton.Visibility = Visibility.Collapsed;
            CancelDownloadButton.Visibility = Visibility.Collapsed;
            ProgressPanel.Visibility = Visibility.Collapsed;

            CheckUpdateButton.IsEnabled = true;

            switch (state)
            {
                case UpdateUiState.Idle:
                    StatusIcon.Glyph = Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Completed;
                    StatusTitle.Text = UpdateStrings.Status_UpToDate;
                    StatusSubtitle.Text = customSubtitle ?? BuildLastCheckSubtitle();
                    CheckUpdateButton.Visibility = Visibility.Visible;
                    break;

                case UpdateUiState.Checking:
                    StatusIcon.Glyph = Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Sync;
                    StatusTitle.Text = UpdateStrings.Status_Checking;
                    StatusSubtitle.Text = "";
                    CheckUpdateButton.Visibility = Visibility.Visible;
                    CheckUpdateButton.IsEnabled = false;
                    ProgressPanel.Visibility = Visibility.Visible;
                    ProgressText.Text = UpdateStrings.Progress_ConnectingServer;
                    ProgressBar.IsIndeterminate = true;
                    break;

                case UpdateUiState.UpdateAvailable:
                    StatusIcon.Glyph = Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Upload;
                    StatusTitle.Text = string.Format(UpdateStrings.Status_NewVersionAvailable, _remoteVersion);
                    StatusSubtitle.Text = customSubtitle ?? string.Format(UpdateStrings.Status_VersionTransition, GetCurrentVersion(), _remoteVersion);
                    UpdateNowButton.Visibility = Visibility.Visible;
                    UpdateLaterButton.Visibility = Visibility.Visible;
                    SkipVersionButton.Visibility = Visibility.Visible;
                    break;

                case UpdateUiState.Downloading:
                    StatusIcon.Glyph = Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Download;
                    StatusTitle.Text = UpdateStrings.Status_Downloading;
                    StatusSubtitle.Text = customSubtitle ?? string.Format(UpdateStrings.Status_TargetVersion, _remoteVersion);
                    ProgressPanel.Visibility = Visibility.Visible;
                    ProgressBar.IsIndeterminate = false;
                    break;

                case UpdateUiState.Downloaded:
                    StatusIcon.Glyph = Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Download;
                    StatusTitle.Text = UpdateStrings.Status_Downloaded;
                    StatusSubtitle.Text = customSubtitle ?? string.Format(UpdateStrings.Status_WillInstallOnExit, _remoteVersion);
                    CheckUpdateButton.Visibility = Visibility.Visible;
                    break;

                case UpdateUiState.NetworkError:
                    StatusIcon.Glyph = Ink_Canvas.Windows.SettingsViews.Handy.SettingsIcons.Error;
                    StatusTitle.Text = UpdateStrings.Status_NetworkError;
                    StatusSubtitle.Text = customSubtitle ?? UpdateStrings.Status_NetworkErrorHint;
                    CheckUpdateButton.Visibility = Visibility.Visible;
                    break;
            }
        }

        private string BuildLastCheckSubtitle()
        {
            string current = GetCurrentVersion();
            return string.Format(UpdateStrings.Status_CurrentVersion, current);
        }

        private static string GetCurrentVersion()
        {
            try
            {
                return System.Reflection.Assembly.GetExecutingAssembly().GetName().Version.ToString();
            }
            catch
            {
                return UpdateStrings.Version_Unknown;
            }
        }

        #endregion

        #region 更新日志

        private async System.Threading.Tasks.Task LoadChangelogAsync()
        {
            try
            {
                ChangelogViewer.Markdown = UpdateStrings.Changelog_Loading;

                // 优先尝试从 GitHub API 获取最新 Release 的 body（带超时，失败则回退到镜像）
                try
                {
                    var apiTask = AutoUpdateHelper.GetAllGithubReleases(SettingsManager.Settings.Startup.UpdateChannel);
                    var completed = await System.Threading.Tasks.Task.WhenAny(apiTask, System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(8)));
                    if (completed == apiTask)
                    {
                        var releases = await apiTask;
                        var latest = releases?
                            .OrderByDescending(r => ParseVersionForSort(r.version))
                            .Select(r => Tuple.Create(r.version, r.downloadUrl, r.releaseNotes))
                            .FirstOrDefault();
                        if (latest != null && !string.IsNullOrWhiteSpace(latest.Item3))
                        {
                            ChangelogViewer.Markdown = latest.Item3;
                            return;
                        }
                        LogHelper.WriteLogToFile("UpdatePage | GitHub API 未返回可用的更新日志，回退到镜像", LogHelper.LogType.Warning);
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("UpdatePage | GitHub API 获取更新日志超时，回退到镜像", LogHelper.LogType.Warning);
                    }
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"UpdatePage | GitHub API 获取更新日志失败，回退到镜像: {ex.Message}", LogHelper.LogType.Warning);
                }

                // 回退到镜像源 UpdateLog.md
                string md = await AutoUpdateHelper.GetUpdateLog(SettingsManager.Settings.Startup.UpdateChannel);
                ChangelogViewer.Markdown = string.IsNullOrEmpty(md) ? UpdateStrings.Changelog_NoData : md;
            }
            catch (Exception ex)
            {
                ChangelogViewer.Markdown = string.Format(UpdateStrings.Changelog_LoadFailed, ex.Message);
            }
        }

        #endregion

        #region 检查 / 下载 / 安装

        private void SyncAvailableUpdateToMainWindow()
        {
            if (Application.Current?.MainWindow is MainWindow mainWindow &&
                !string.IsNullOrEmpty(_remoteVersion))
            {
                mainWindow.AvailableLatestVersion = _remoteVersion;
                mainWindow.AvailableLatestLineGroup = _remoteLineGroup;
                mainWindow.AvailableLatestReleaseNotes = _remoteReleaseNotes;
            }
        }

        private async void CheckUpdateButton_Click(object sender, RoutedEventArgs e)
        {
            ApplyState(UpdateUiState.Checking);
            try
            {
                LogHelper.WriteLogToFile("ManualUpdate | Manual update button clicked");

                // 手动检查跳过自动更新灰度策略，但不强制把当前同版本或更旧版本误报为可更新
                var (remoteVersion, lineGroup, apiReleaseNotes) = await AutoUpdateHelper.CheckForUpdates(
                    SettingsManager.Settings.Startup.UpdateChannel,
                    alwaysGetRemote: false,
                    isVersionFix: false,
                    isManualCheck: true);

                if (!string.IsNullOrEmpty(remoteVersion))
                {
                    _remoteVersion = remoteVersion;
                    _remoteLineGroup = lineGroup;
                    _remoteReleaseNotes = apiReleaseNotes;
                    SyncAvailableUpdateToMainWindow();

                    if (!string.IsNullOrEmpty(apiReleaseNotes))
                        ChangelogViewer.Markdown = apiReleaseNotes;

                    ApplyState(UpdateUiState.UpdateAvailable);
                }
                else
                {
                    ApplyState(UpdateUiState.Idle);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"Error in CheckUpdateButton_Click: {ex.Message}", LogHelper.LogType.Error);
                ApplyState(UpdateUiState.NetworkError, ex.Message);
            }
        }

        private bool _downloadCancelled;

        private async System.Threading.Tasks.Task<bool> DownloadWithProgressAsync()
        {
            _downloadCancelled = false;
            var availableGroups = await AutoUpdateHelper.GetAvailableLineGroupsOrdered(SettingsManager.Settings.Startup.UpdateChannel);
            var groups = AutoUpdateHelper.BuildDownloadGroupOrder(_remoteLineGroup, availableGroups);
            if (groups == null || groups.Count == 0)
            {
                LogHelper.WriteLogToFile("UpdatePage | 没有可用的下载线路组", LogHelper.LogType.Error);
                return false;
            }
            return await AutoUpdateHelper.DownloadSetupFileWithFallback(_remoteVersion, groups, (percent, text) =>
            {
                if (_downloadCancelled) return;
                Dispatcher.Invoke(() =>
                {
                    if (_state != UpdateUiState.Downloading) return;
                    ProgressBar.IsIndeterminate = false;
                    ProgressBar.Value = percent;
                    ProgressText.Text = text;
                });
            });
        }

        private async void UpdateNowButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_remoteVersion)) return;

            ApplyState(UpdateUiState.Downloading);
            CancelDownloadButton.Visibility = Visibility.Visible;
            ProgressBar.Value = 0;
            ProgressText.Text = UpdateStrings.Progress_PreparingDownload;

            try
            {
                bool ok = await DownloadWithProgressAsync();

                if (!ok)
                {
                    ApplyState(UpdateUiState.NetworkError, GetDownloadFailureMessage());
                    return;
                }

                SyncAvailableUpdateToMainWindow();

                MessageBoxResult result = MessageBoxHelper.Show(
                    this,
                    UpdateStrings.InstallUpdate_Msg,
                    UpdateStrings.InstallUpdate_Title,
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Information);

                if (result == MessageBoxResult.OK)
                {
                    bool started = AutoUpdateHelper.InstallNewVersionApp(_remoteVersion, true);
                    if (!started)
                    {
                        ApplyState(UpdateUiState.NetworkError, UpdateStrings.Msg_UpdateDownloadFailed);
                    }
                }
                else
                {
                    ApplyState(UpdateUiState.Downloaded);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"Error in UpdateNowButton_Click: {ex.Message}", LogHelper.LogType.Error);
                ApplyState(UpdateUiState.NetworkError, GetDownloadFailureMessage(ex.Message));
            }
        }

        private static string GetDownloadFailureMessage(string fallback = null)
        {
            switch (AutoUpdateHelper.LastDownloadFailure)
            {
                case AutoUpdateHelper.DownloadFailureReason.IntegrityCheckFailed:
                    return UpdateStrings.Msg_UpdateIntegrityFailed;
                case AutoUpdateHelper.DownloadFailureReason.FileInUse:
                    return UpdateStrings.Msg_UpdateFileInUse;
                case AutoUpdateHelper.DownloadFailureReason.MergeFailed:
                    return string.IsNullOrEmpty(fallback)
                        ? UpdateStrings.Msg_UpdateMergeFailedNoDetail
                        : string.Format(UpdateStrings.Msg_UpdateMergeFailed, fallback);
                case AutoUpdateHelper.DownloadFailureReason.Cancelled:
                    return UpdateStrings.Msg_UpdateCancelled;
                default:
                    return string.IsNullOrEmpty(fallback)
                        ? UpdateStrings.Msg_UpdateDownloadFailed
                        : fallback;
            }
        }

        private async void UpdateLaterButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_remoteVersion)) return;

            ApplyState(UpdateUiState.Downloading);
            CancelDownloadButton.Visibility = Visibility.Visible;
            ProgressBar.Value = 0;
            ProgressText.Text = UpdateStrings.Progress_DownloadingBackground;

            try
            {
                bool ok = await DownloadWithProgressAsync();

                if (!ok)
                {
                    ApplyState(UpdateUiState.NetworkError, GetDownloadFailureMessage());
                    return;
                }

                SyncAvailableUpdateToMainWindow();
                SettingsManager.Settings.Startup.IsAutoUpdate = true;
                SettingsManager.Settings.Startup.IsAutoUpdateWithSilence = true;
                SettingsManager.SaveSettingsToFile();
                CardAutoUpdate.IsOn = true;
                CardSilentUpdate.IsOn = true;

                SettingsActionHub.OnStartSilentUpdateTimer();
                ApplyState(UpdateUiState.Downloaded);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"Error in UpdateLaterButton_Click: {ex.Message}", LogHelper.LogType.Error);
                ApplyState(UpdateUiState.NetworkError, GetDownloadFailureMessage(ex.Message));
            }
        }

        private void SkipVersionButton_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrEmpty(_remoteVersion)) return;
            if (_remoteLineGroup?.IsPolicyControlled == true &&
                _remoteLineGroup.PolicySeverity.HasValue &&
                !UpdatePolicyEngine.AllowsSkip(_remoteLineGroup.PolicySeverity.Value))
            {
                LogHelper.WriteLogToFile(
                    $"ManualUpdate | Policy severity {_remoteLineGroup.PolicySeverity.Value} does not allow skipping {_remoteVersion}",
                    LogHelper.LogType.Warning);
                return;
            }

            SettingsManager.Settings.Startup.SkippedVersion = _remoteVersion;
            SettingsManager.SaveSettingsToFile();
            LogHelper.WriteLogToFile($"ManualUpdate | User chose to skip version {_remoteVersion}");

            ApplyState(UpdateUiState.Idle, string.Format(UpdateStrings.Status_SkippedVersion, _remoteVersion));
        }

        private void CancelDownloadButton_Click(object sender, RoutedEventArgs e)
        {
            _downloadCancelled = true;
            AutoUpdateHelper.RequestCancelDownload();
            ApplyState(UpdateUiState.UpdateAvailable);
        }

        #endregion

        #region 本地版本管理与清理

        private void InitializeRetainedVersionsComboBox()
        {
            for (int count = 0; count <= InstalledVersionManager.MaxRetainedOldVersions; count++)
            {
                RetainedOldVersionsComboBox.Items.Add(new ComboBoxItem
                {
                    Content = string.Format(UpdateStrings.Installed_RetainCountOption, count),
                    Tag = count
                });
            }
            SelectRetainedVersionsValue(InstalledVersionManager.DefaultRetainedOldVersions);
        }

        private void SelectRetainedVersionsValue(int count)
        {
            int clamped = Math.Max(0, Math.Min(InstalledVersionManager.MaxRetainedOldVersions, count));
            _isChangingRetainedVersionsInternally = true;
            try
            {
                foreach (object item in RetainedOldVersionsComboBox.Items)
                {
                    if (item is ComboBoxItem comboItem &&
                        comboItem.Tag is int itemCount &&
                        itemCount == clamped)
                    {
                        RetainedOldVersionsComboBox.SelectedItem = comboItem;
                        return;
                    }
                }
            }
            finally
            {
                _isChangingRetainedVersionsInternally = false;
            }
        }

        private void UpdateInstalledCurrentVersionText()
        {
            string version = InstalledVersionManager.GetCurrentRuntimeVersion(App.InstallRootPath);
            if (string.IsNullOrWhiteSpace(version) && !string.IsNullOrWhiteSpace(App.AppVersion))
            {
                int suffixIndex = App.AppVersion.IndexOf(' ');
                version = suffixIndex > 0
                    ? App.AppVersion.Substring(0, suffixIndex)
                    : App.AppVersion;
            }
            InstalledCurrentVersionText.Text = string.IsNullOrWhiteSpace(version)
                ? UpdateStrings.Version_Unknown
                : version;
        }

        private async System.Threading.Tasks.Task LoadInstalledVersionsAsync()
        {
            if (_isLoadingInstalledVersions) return;
            _isLoadingInstalledVersions = true;
            UpdateActionButtonsState();

            try
            {
                string installRoot = App.InstallRootPath;
                string dataRoot = App.RootPath;
                string runtimeDirectory = AppContext.BaseDirectory;
                int keepOldVersions = SettingsManager.Settings?.Startup?.MaxRetainedOldVersions
                    ?? InstalledVersionManager.DefaultRetainedOldVersions;

                InstalledVersionSnapshot snapshot =
                    await System.Threading.Tasks.Task.Run(() =>
                    {
                        IReadOnlyList<InstalledAppVersion> versions = InstalledVersionManager.ListInstalledVersions(
                            installRoot,
                            dataRoot,
                            runtimeDirectory);
                        InstalledVersionCleanupPlan cleanupPlan = InstalledVersionManager.PlanCleanupOldVersions(
                            installRoot,
                            dataRoot,
                            keepOldVersions,
                            runtimeDirectory);
                        return new InstalledVersionSnapshot
                        {
                            Versions = versions,
                            CleanupPlan = cleanupPlan
                        };
                    });

                string previousSelectedVersion = _selectedInstalledVersion?.Version;
                _installedVersionList = snapshot.Versions
                    .Select(version => new InstalledVersionItem
                    {
                        Version = version.Version,
                        DirectoryPath = version.DirectoryPath,
                        SizeBytes = version.SizeBytes,
                        IsActive = version.IsActive,
                        IsCurrentProcess = version.IsCurrentProcess,
                        IsPendingTarget = version.IsPendingTarget,
                        DisplayText = BuildInstalledVersionDisplayText(version)
                    })
                    .ToList();

                InstalledVersionComboBox.ItemsSource = _installedVersionList;
                InstalledVersionsEmptyText.Visibility = _installedVersionList.Count == 0
                    ? Visibility.Visible
                    : Visibility.Collapsed;

                if (_installedVersionList.Count > 0)
                {
                    InstalledVersionItem selection = !string.IsNullOrWhiteSpace(previousSelectedVersion)
                        ? _installedVersionList.FirstOrDefault(
                            version => string.Equals(
                                version.Version,
                                previousSelectedVersion,
                                StringComparison.OrdinalIgnoreCase))
                        : null;
                    selection ??= _installedVersionList.FirstOrDefault(version => version.IsActive);
                    selection ??= _installedVersionList[0];
                    InstalledVersionComboBox.SelectedItem = selection;
                    _selectedInstalledVersion = selection;
                }
                else
                {
                    _selectedInstalledVersion = null;
                    InstalledVersionComboBox.SelectedItem = null;
                }

                UpdateCleanupSummary(snapshot.CleanupPlan);
                UpdateInstalledCurrentVersionText();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 加载本地版本列表失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                _installedVersionList = new List<InstalledVersionItem>();
                _selectedInstalledVersion = null;
                InstalledVersionComboBox.ItemsSource = null;
                InstalledVersionsEmptyText.Visibility = Visibility.Visible;
                UpdateCleanupSummary(null);
            }
            finally
            {
                _isLoadingInstalledVersions = false;
                UpdateActionButtonsState();
            }
        }

        private static string BuildInstalledVersionDisplayText(InstalledAppVersion version)
        {
            string size = FormatByteSize(version.SizeBytes);
            if (version.IsActive || version.IsCurrentProcess)
            {
                return string.Format(
                    UpdateStrings.Installed_VersionCurrent,
                    version.Version,
                    size);
            }
            if (version.IsPendingTarget)
            {
                return string.Format(
                    UpdateStrings.Installed_VersionPending,
                    version.Version,
                    size);
            }
            return string.Format(
                UpdateStrings.Installed_VersionEntry,
                version.Version,
                size);
        }

        private void UpdateCleanupSummary(InstalledVersionCleanupPlan cleanupPlan)
        {
            _cleanupCandidateCount = cleanupPlan?.VersionsToDelete?.Count ?? 0;
            if (_cleanupCandidateCount == 0)
            {
                CleanupSummaryText.Text = UpdateStrings.Installed_CleanupNoCandidates;
            }
            else
            {
                CleanupSummaryText.Text = string.Format(
                    UpdateStrings.Installed_CleanupSummary,
                    _cleanupCandidateCount,
                    FormatByteSize(cleanupPlan.ReclaimableBytes));
            }
            UpdateActionButtonsState();
        }

        private void UpdateActionButtonsState()
        {
            bool busy = _isLoadingInstalledVersions || _isSwitchingLocalVersion || _isCleaningOldVersions;
            InstalledVersionComboBox.IsEnabled = !busy && _installedVersionList.Count > 0;
            RetainedOldVersionsComboBox.IsEnabled = !busy;
            SwitchInstalledVersionButton.IsEnabled = !busy &&
                _selectedInstalledVersion != null &&
                !_selectedInstalledVersion.IsActive &&
                !_selectedInstalledVersion.IsCurrentProcess;
            CleanupOldVersionsButton.IsEnabled = !busy && _cleanupCandidateCount > 0;
        }

        private void InstalledVersionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedInstalledVersion = InstalledVersionComboBox.SelectedItem as InstalledVersionItem;
            UpdateActionButtonsState();
        }

        private async void RetainedOldVersionsComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (_isChangingRetainedVersionsInternally) return;
            if (!(RetainedOldVersionsComboBox.SelectedItem is ComboBoxItem comboItem) ||
                !(comboItem.Tag is int keepCount))
            {
                return;
            }

            if (SettingsManager.Settings.Startup.MaxRetainedOldVersions == keepCount)
                return;

            SettingsManager.Settings.Startup.MaxRetainedOldVersions = keepCount;
            SettingsManager.SaveSettingsToFile();
            LogHelper.WriteLogToFile($"InstalledVersion | 保留旧版本数量改为 {keepCount}");
            await LoadInstalledVersionsAsync();
        }

        private async void SwitchInstalledVersionButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isSwitchingLocalVersion || _selectedInstalledVersion == null) return;

            InstalledVersionItem target = _selectedInstalledVersion;
            if (target.IsActive || target.IsCurrentProcess) return;

            string currentVersion = InstalledVersionManager.GetCurrentRuntimeVersion(App.InstallRootPath);
            bool isRollback = !string.IsNullOrWhiteSpace(currentVersion) &&
                InstalledVersionManager.ParseVersionForSorting(target.Version) <
                InstalledVersionManager.ParseVersionForSorting(currentVersion);

            if (isRollback)
            {
                int days = await AskPauseDaysAsync();
                if (days == RollbackCancelled)
                {
                    LogHelper.WriteLogToFile("InstalledVersion | 用户取消了本地版本回退");
                    return;
                }
                ApplyAutoUpdatePolicyAfterRollback(days);
            }
            else
            {
                MessageBoxResult result = MessageBoxHelper.Show(
                    this,
                    string.Format(UpdateStrings.Installed_SwitchConfirmBody, target.Version),
                    UpdateStrings.Installed_SwitchConfirmTitle,
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Question);
                if (result != MessageBoxResult.OK) return;
            }

            _isSwitchingLocalVersion = true;
            UpdateActionButtonsState();
            LocalVersionStatusText.Text = string.Format(UpdateStrings.Installed_SwitchInProgress, target.Version);
            LocalVersionStatusBorder.Visibility = Visibility.Visible;

            bool wasProcessProtectionEnabled = ProcessProtectionManager.Enabled;
            if (wasProcessProtectionEnabled)
            {
                try { ProcessProtectionManager.DisableSynchronously(); } catch { }
            }

            App.IsUpdateInstalling = true;
            bool launched = VersionedUpdateManager.TryLaunchInstalledVersion(target.Version, true, out string error);
            if (!launched)
            {
                App.IsUpdateInstalling = false;
                if (wasProcessProtectionEnabled)
                {
                    try { ProcessProtectionManager.SetEnabled(true); } catch { }
                }
                _isSwitchingLocalVersion = false;
                LocalVersionStatusBorder.Visibility = Visibility.Collapsed;
                UpdateActionButtonsState();
                MessageBoxHelper.Show(
                    this,
                    string.Format(UpdateStrings.Installed_SwitchFailedBody, error ?? UpdateStrings.Version_Unknown),
                    UpdateStrings.Installed_SwitchFailedTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            LogHelper.WriteLogToFile($"InstalledVersion | 用户确认切换到本地版本 {target.Version}");
            App.IsAppExitByUser = true;
            Application.Current.Shutdown();
        }

        private void ApplyAutoUpdatePolicyAfterRollback(int days)
        {
            Startup startup = SettingsManager.Settings.Startup;
            if (days == RollbackNeverAutoUpdate)
            {
                startup.IsAutoUpdate = false;
                startup.IsAutoUpdateWithSilence = false;
                startup.AutoUpdatePauseUntilDate = "";
                LogHelper.WriteLogToFile("InstalledVersion | 用户选择永不自动更新，已关闭自动检查更新");
            }
            else if (days == 0)
            {
                startup.AutoUpdatePauseUntilDate = "";
            }
            else
            {
                DateTime pauseUntilDate = DateTime.Now.AddDays(days);
                startup.AutoUpdatePauseUntilDate = pauseUntilDate.ToString("yyyy-MM-dd");
                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 本地回退后暂停自动更新 {days} 天，截止日期: {pauseUntilDate:yyyy-MM-dd}");
            }
            SettingsManager.SaveSettingsToFile();

            if (CardAutoUpdate != null)
                CardAutoUpdate.IsOn = startup.IsAutoUpdate;
            if (CardSilentUpdate != null)
                CardSilentUpdate.IsOn = startup.IsAutoUpdateWithSilence;
        }

        private async void CleanupOldVersionsButton_Click(object sender, RoutedEventArgs e)
        {
            if (_isCleaningOldVersions) return;

            string installRoot = App.InstallRootPath;
            string dataRoot = App.RootPath;
            string runtimeDirectory = AppContext.BaseDirectory;
            int keepOldVersions = SettingsManager.Settings?.Startup?.MaxRetainedOldVersions
                ?? InstalledVersionManager.DefaultRetainedOldVersions;

            InstalledVersionCleanupPlan cleanupPlan;
            try
            {
                cleanupPlan = await System.Threading.Tasks.Task.Run(
                    () => InstalledVersionManager.PlanCleanupOldVersions(
                        installRoot,
                        dataRoot,
                        keepOldVersions,
                        runtimeDirectory));
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 计算旧版本清理计划失败: {ex.Message}",
                    LogHelper.LogType.Error);
                MessageBoxHelper.Show(
                    this,
                    string.Format(UpdateStrings.Installed_CleanupFailedBody, ex.Message),
                    UpdateStrings.Installed_CleanupFailedTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
                return;
            }

            if (cleanupPlan.VersionsToDelete.Count == 0)
            {
                UpdateCleanupSummary(cleanupPlan);
                LocalVersionStatusText.Text = UpdateStrings.Installed_CleanupNoCandidates;
                LocalVersionStatusBorder.Visibility = Visibility.Visible;
                return;
            }

            string versionList = string.Join(
                Environment.NewLine,
                cleanupPlan.VersionsToDelete.Select(version => "app-" + version.Version));
            MessageBoxResult confirm = MessageBoxHelper.Show(
                this,
                string.Format(
                    UpdateStrings.Installed_CleanupConfirmBody,
                    cleanupPlan.VersionsToDelete.Count,
                    FormatByteSize(cleanupPlan.ReclaimableBytes),
                    versionList),
                UpdateStrings.Installed_CleanupConfirmTitle,
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);
            if (confirm != MessageBoxResult.Yes) return;

            _isCleaningOldVersions = true;
            UpdateActionButtonsState();
            LocalVersionStatusText.Text = UpdateStrings.Installed_CleanupInProgress;
            LocalVersionStatusBorder.Visibility = Visibility.Visible;

            try
            {
                InstalledVersionCleanupResult result = await System.Threading.Tasks.Task.Run(
                    () => InstalledVersionManager.CleanupOldVersions(
                        installRoot,
                        dataRoot,
                        keepOldVersions,
                        runtimeDirectory));

                LocalVersionStatusText.Text = result.HasFailures
                    ? string.Format(
                        UpdateStrings.Installed_CleanupPartialResult,
                        result.DeletedVersions.Count,
                        FormatByteSize(result.FreedBytes),
                        result.FailedVersions.Count)
                    : string.Format(
                        UpdateStrings.Installed_CleanupResult,
                        result.DeletedVersions.Count,
                        FormatByteSize(result.FreedBytes));

                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 手动清理完成: deleted={result.DeletedVersions.Count}, freed={result.FreedBytes}, failed={result.FailedVersions.Count}");
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"InstalledVersion | 手动清理旧版本失败: {ex.Message}",
                    LogHelper.LogType.Error);
                LocalVersionStatusBorder.Visibility = Visibility.Collapsed;
                MessageBoxHelper.Show(
                    this,
                    string.Format(UpdateStrings.Installed_CleanupFailedBody, ex.Message),
                    UpdateStrings.Installed_CleanupFailedTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                _isCleaningOldVersions = false;
            }

            await LoadInstalledVersionsAsync();
        }

        private static string FormatByteSize(long bytes)
        {
            if (bytes < 1024) return $"{Math.Max(0, bytes)} B";
            double value = bytes;
            string[] units = { "KB", "MB", "GB", "TB" };
            int unitIndex = 0;
            while (value >= 1024 && unitIndex < units.Length - 1)
            {
                value /= 1024;
                unitIndex++;
            }
            return $"{value:0.##} {units[unitIndex]}";
        }

        #endregion

        #region 历史版本回滚

        private async void UpdateTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (e.OriginalSource != UpdateTabControl) return;
            if (UpdateTabControl.SelectedItem == HistoryTabItem && !_isHistoryLoaded)
            {
                await LoadHistoryAsync();
            }
            else if (UpdateTabControl.SelectedItem == InstalledVersionsTabItem)
            {
                await LoadInstalledVersionsAsync();
            }
        }

        private async void HistoryTabItem_GotFocus(object sender, RoutedEventArgs e)
        {
            // 兼容用户首次切到历史版本 Tab 时再加载
            if (_isHistoryLoaded) return;
            await LoadHistoryAsync();
        }

        private async System.Threading.Tasks.Task LoadHistoryAsync()
        {
            try
            {
                _isHistoryLoaded = true;
                ReleaseNotesViewer.Markdown = UpdateStrings.History_Loading;
                RollbackButton.IsEnabled = false;

                var releases = await AutoUpdateHelper.GetAllGithubReleases(SettingsManager.Settings.Startup.UpdateChannel);
                _versionList = releases
                    .Select(r => new VersionItem { Version = r.version, DownloadUrl = r.downloadUrl, ReleaseNotes = r.releaseNotes })
                    .OrderByDescending(v => ParseVersionForSort(v.Version))
                    .ToList();
                VersionComboBox.ItemsSource = _versionList;

                if (_versionList.Count > 0)
                {
                    VersionComboBox.SelectedIndex = 0;
                    RollbackButton.IsEnabled = true;
                }
                else
                {
                    ReleaseNotesViewer.Markdown = UpdateStrings.History_NoData;
                }
            }
            catch (Exception ex)
            {
                ReleaseNotesViewer.Markdown = string.Format(UpdateStrings.History_LoadFailed, ex.Message);
            }
        }

        private static Version ParseVersionForSort(string version)
        {
            var v = (version ?? "").TrimStart('v', 'V');
            int suffixIndex = v.IndexOf('-');
            if (suffixIndex > 0) v = v.Substring(0, suffixIndex);
            return Version.TryParse(v, out var result) ? result : new Version(0, 0, 0, 0);
        }

        private void VersionComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            _selectedHistoricalItem = VersionComboBox.SelectedItem as VersionItem;
            if (_selectedHistoricalItem != null)
            {
                ReleaseNotesViewer.Markdown = _selectedHistoricalItem.ReleaseNotes ?? UpdateStrings.History_NoChangelog;
                LogHelper.WriteLogToFile($"HistoryRollback | 用户选择版本: {_selectedHistoricalItem.Version}");
            }
            Keyboard.ClearFocus();
        }

        private async void RollbackButton_Click(object sender, RoutedEventArgs e)
        {
            if (_selectedHistoricalItem == null) return;

            int days = await AskPauseDaysAsync();
            if (days == RollbackCancelled)
            {
                LogHelper.WriteLogToFile("HistoryRollback | 用户取消了回滚操作");
                return;
            }

            ApplyAutoUpdatePolicyAfterRollback(days);

            LogHelper.WriteLogToFile($"HistoryRollback | 用户确认回滚，目标版本: {_selectedHistoricalItem.Version}");
            RollbackButton.IsEnabled = false;
            VersionComboBox.IsEnabled = false;
            RollbackProgressPanel.Visibility = Visibility.Visible;
            RollbackProgressBar.Value = 0;
            RollbackProgressText.Text = UpdateStrings.Progress_PreparingDownload;

            bool downloadSuccess = false;
            try
            {
                downloadSuccess = await AutoUpdateHelper.StartManualDownloadAndInstall(
                    _selectedHistoricalItem.Version,
                    SettingsManager.Settings.Startup.UpdateChannel,
                    (percent, text) =>
                    {
                        Dispatcher.Invoke(() =>
                        {
                            RollbackProgressBar.Value = percent;
                            RollbackProgressText.Text = text;
                        });
                    });
            }
            catch (Exception ex)
            {
                RollbackProgressText.Text = string.Format(UpdateStrings.Rollback_DownloadFailedMsg, ex.Message);
                LogHelper.WriteLogToFile($"HistoryRollback | 下载异常: {ex.Message}", LogHelper.LogType.Error);
            }

            if (downloadSuccess)
            {
                RollbackProgressBar.Value = 100;
                RollbackProgressText.Text = UpdateStrings.Rollback_DownloadComplete;
            }
            else
            {
                RollbackProgressText.Text = UpdateStrings.Rollback_DownloadFailedRetry;
                RollbackButton.IsEnabled = true;
                VersionComboBox.IsEnabled = true;
            }
        }

        private async System.Threading.Tasks.Task<int> AskPauseDaysAsync()
        {
            var dialog = new ContentDialog
            {
                Title = UpdateStrings.PauseAutoUpdate_Title,
                PrimaryButtonText = UpdateStrings.Btn_OK,
                SecondaryButtonText = CommonStrings.Common_Cancel
            };

            var panel = new Ink_Canvas.Windows.SettingsViews.Handy.SimpleStackPanel
            {
                Spacing = 16,
                Margin = new Thickness(0, 10, 0, 0)
            };

            var textBlock = new TextBlock
            {
                Text = UpdateStrings.PauseAutoUpdate_SelectDuration,
                FontSize = 14
            };

            var daysComboBox = new ComboBox
            {
                Width = 200,
                Height = 36,
                HorizontalAlignment = HorizontalAlignment.Left
            };
            daysComboBox.Items.Add(new ComboBoxItem
            {
                Content = UpdateStrings.PauseAutoUpdate_NoPause,
                Tag = 0
            });
            for (int i = 1; i <= 7; i++)
            {
                daysComboBox.Items.Add(new ComboBoxItem { Content = string.Format(UpdateStrings.PauseAutoUpdate_Days, i), Tag = i });
            }
            daysComboBox.Items.Add(new ComboBoxItem
            {
                Content = UpdateStrings.PauseAutoUpdate_Never,
                Tag = RollbackNeverAutoUpdate
            });
            daysComboBox.SelectedIndex = 0;

            panel.Children.Add(textBlock);
            panel.Children.Add(daysComboBox);
            dialog.Content = panel;

            var result = await dialog.ShowAsync();
            if (result != ContentDialogResult.Primary) return RollbackCancelled;

            if (daysComboBox.SelectedItem is ComboBoxItem cbi && cbi.Tag is int days)
                return days;

            return 1;
        }

        #endregion

        #region 维护

        private async void FixVersionButton_Click(object sender, RoutedEventArgs e)
        {
            var confirm = MessageBoxHelper.Show(
                this,
                UpdateStrings.FixVersion_ConfirmBody,
                UpdateStrings.FixVersion_ConfirmTitle,
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (confirm != MessageBoxResult.Yes) return;

            FixVersionButton.IsEnabled = false;
            FixVersionButton.Content = UpdateStrings.FixVersion_InProgress;

            try
            {
                bool result = await AutoUpdateHelper.FixVersion(SettingsManager.Settings.Startup.UpdateChannel);
                if (!result)
                {
                    MessageBoxHelper.Show(
                        this,
                        UpdateStrings.FixVersion_FailedBody,
                        UpdateStrings.FixVersion_FailedTitle,
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"Error in FixVersionButton_Click: {ex.Message}", LogHelper.LogType.Error);
                MessageBoxHelper.Show(
                    this,
                    string.Format(UpdateStrings.FixVersion_ErrorBody, ex.Message),
                    UpdateStrings.FixVersion_ErrorTitle,
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
            finally
            {
                FixVersionButton.IsEnabled = true;
                FixVersionButton.Content = BtnStrings.VersionFix;
            }
        }

        #endregion
    }
}
