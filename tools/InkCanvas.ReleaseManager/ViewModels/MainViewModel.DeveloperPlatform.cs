using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed partial class MainViewModel
    {
        private const string DeveloperPlatformCredentialTarget =
            "InkCanvas.ReleaseManager/DeveloperPlatform";
        private const int RecentTelemetryFetchLimit = 500;
        private const int RecentTelemetryPageSize = 50;

        private readonly DeveloperPlatformAuthService _developerAuthService =
            new DeveloperPlatformAuthService();
        private readonly CredentialStore _developerCredentialStore =
            new CredentialStore(DeveloperPlatformCredentialTarget);
        private readonly TelemetryHistoryCache _telemetryHistoryCache =
            new TelemetryHistoryCache();
        private DeveloperPlatformClient _developerClient;
        private DeveloperPlatformUser _developerUser;
        private DeveloperPlatformSoftware _developerSoftware;
        private AnnouncementRowViewModel _selectedAnnouncement;
        private bool _isDeveloperPlatformConnected;
        private string _announcementSummaryText = string.Empty;
        private string _announcementStatusText = string.Empty;
        private string _telemetrySummaryText = string.Empty;
        private string _telemetryStatusText = string.Empty;
        private string _developerAccountTitle = string.Empty;
        private string _developerAccountSubtitle = string.Empty;
        private string _developerSoftwareText = string.Empty;
        private string _telemetryTotalText = "0";
        private string _telemetryUniqueDevicesText = "0";
        private string _telemetryIssueCountText = "0";
        private string _channelSwitcherCountText = string.Empty;
        private bool _hasChannelSwitches;
        private readonly List<TelemetryDataRowViewModel> _allRecentTelemetry =
            new List<TelemetryDataRowViewModel>();
        private string _recentTelemetryDeviceFilter = string.Empty;
        private string _recentTelemetryTimeFilter = "all";
        private string _recentTelemetryDataTypeFilter = string.Empty;
        private string _recentTelemetryVersionFilter = string.Empty;
        private string _recentTelemetryEnvironmentFilter = string.Empty;
        private string _recentTelemetryOperatingSystemFilter = string.Empty;
        private string _recentTelemetryCountText = string.Empty;
        private bool _hasMoreRecentTelemetry;
        private bool _canLoadOlderRecentTelemetry;
        private int _recentTelemetryVisibleCount = RecentTelemetryPageSize;
        private int? _recentTelemetryNextPage;
        private long _recentTelemetryServerTotalCount;
        private bool _suppressRecentTelemetryRefresh;
        private CancellationTokenSource _recentTelemetryReloadCts;
        private CancellationTokenSource _telemetryHistorySyncCts;
        private bool _hasFullRecentTelemetryCache;
        private bool _isSyncingTelemetryHistory;
        private bool _useFullHistoryMetrics;
        private List<DeveloperTelemetryIssue> _lastTelemetryIssues =
            new List<DeveloperTelemetryIssue>();
        private string _telemetryRawTotalText = string.Empty;
        private string _telemetryCacheStatusText = string.Empty;
        private string _telemetryTotalMetricLabel = string.Empty;

        internal DeveloperPlatformClient DeveloperClient => _developerClient;
        internal DeveloperPlatformAuthService DeveloperAuth => _developerAuthService;
        internal CredentialStore DeveloperCredentials => _developerCredentialStore;

        public ObservableCollection<AnnouncementRowViewModel> Announcements { get; } =
            new ObservableCollection<AnnouncementRowViewModel>();
        public ObservableCollection<TelemetryDistributionItem> VersionDistribution { get; } =
            new ObservableCollection<TelemetryDistributionItem>();
        public ObservableCollection<TelemetryDistributionItem> ChannelDistribution { get; } =
            new ObservableCollection<TelemetryDistributionItem>();
        public ObservableCollection<TelemetryDistributionItem> ChannelSwitchDistribution { get; } =
            new ObservableCollection<TelemetryDistributionItem>();
        public ObservableCollection<TelemetryDistributionItem> EnvironmentDistribution { get; } =
            new ObservableCollection<TelemetryDistributionItem>();
        public ObservableCollection<TelemetryDistributionItem> OsDistribution { get; } =
            new ObservableCollection<TelemetryDistributionItem>();
        public ObservableCollection<TelemetryIssueRowViewModel> TelemetryIssues { get; } =
            new ObservableCollection<TelemetryIssueRowViewModel>();
        public ObservableCollection<TelemetryDataRowViewModel> RecentTelemetry { get; } =
            new ObservableCollection<TelemetryDataRowViewModel>();
        public ObservableCollection<TelemetryFilterOption> RecentTelemetryTypeOptions { get; } =
            new ObservableCollection<TelemetryFilterOption>();
        public ObservableCollection<TelemetryFilterOption> RecentTelemetryVersionOptions { get; } =
            new ObservableCollection<TelemetryFilterOption>();
        public ObservableCollection<TelemetryFilterOption> RecentTelemetryEnvironmentOptions { get; } =
            new ObservableCollection<TelemetryFilterOption>();
        public ObservableCollection<TelemetryFilterOption> RecentTelemetryOperatingSystemOptions { get; } =
            new ObservableCollection<TelemetryFilterOption>();

        public AnnouncementRowViewModel SelectedAnnouncement
        {
            get => _selectedAnnouncement;
            set => SetProperty(ref _selectedAnnouncement, value);
        }

        public bool IsDeveloperPlatformConnected
        {
            get => _isDeveloperPlatformConnected;
            private set
            {
                if (SetProperty(ref _isDeveloperPlatformConnected, value))
                {
                    OnPropertyChanged(nameof(IsDeveloperPlatformDisconnected));
                }
            }
        }

        public bool IsDeveloperPlatformDisconnected => !IsDeveloperPlatformConnected;

        public string AnnouncementSummaryText
        {
            get => _announcementSummaryText;
            private set => SetProperty(ref _announcementSummaryText, value ?? string.Empty);
        }

        public string AnnouncementStatusText
        {
            get => _announcementStatusText;
            private set => SetProperty(ref _announcementStatusText, value ?? string.Empty);
        }

        public string TelemetrySummaryText
        {
            get => _telemetrySummaryText;
            private set => SetProperty(ref _telemetrySummaryText, value ?? string.Empty);
        }

        public string TelemetryStatusText
        {
            get => _telemetryStatusText;
            private set => SetProperty(ref _telemetryStatusText, value ?? string.Empty);
        }

        public string DeveloperAccountTitle
        {
            get => _developerAccountTitle;
            private set => SetProperty(ref _developerAccountTitle, value ?? string.Empty);
        }

        public string DeveloperAccountSubtitle
        {
            get => _developerAccountSubtitle;
            private set => SetProperty(ref _developerAccountSubtitle, value ?? string.Empty);
        }

        public string DeveloperSoftwareText
        {
            get => _developerSoftwareText;
            private set => SetProperty(ref _developerSoftwareText, value ?? string.Empty);
        }

        public string TelemetryTotalText
        {
            get => _telemetryTotalText;
            private set => SetProperty(ref _telemetryTotalText, value ?? "0");
        }

        public string TelemetryUniqueDevicesText
        {
            get => _telemetryUniqueDevicesText;
            private set => SetProperty(ref _telemetryUniqueDevicesText, value ?? "0");
        }

        public string TelemetryIssueCountText
        {
            get => _telemetryIssueCountText;
            private set => SetProperty(ref _telemetryIssueCountText, value ?? "0");
        }

        public string ChannelSwitcherCountText
        {
            get => _channelSwitcherCountText;
            private set => SetProperty(ref _channelSwitcherCountText, value ?? string.Empty);
        }

        public bool HasChannelSwitches
        {
            get => _hasChannelSwitches;
            private set => SetProperty(ref _hasChannelSwitches, value);
        }

        public string RecentTelemetryDeviceFilter
        {
            get => _recentTelemetryDeviceFilter;
            set
            {
                if (SetProperty(ref _recentTelemetryDeviceFilter, value ?? string.Empty) &&
                    !_suppressRecentTelemetryRefresh)
                {
                    RefreshRecentTelemetryView(resetPage: true);
                    ScheduleRecentTelemetryServerReload();
                }
            }
        }

        public string RecentTelemetryTimeFilter
        {
            get => _recentTelemetryTimeFilter;
            set
            {
                if (SetProperty(ref _recentTelemetryTimeFilter, value ?? "all") &&
                    !_suppressRecentTelemetryRefresh)
                {
                    RefreshRecentTelemetryView(resetPage: true);
                }
            }
        }

        public string RecentTelemetryDataTypeFilter
        {
            get => _recentTelemetryDataTypeFilter;
            set
            {
                if (SetProperty(ref _recentTelemetryDataTypeFilter, value ?? string.Empty) &&
                    !_suppressRecentTelemetryRefresh)
                {
                    RefreshRecentTelemetryView(resetPage: true);
                    ScheduleRecentTelemetryServerReload();
                }
            }
        }

        public string RecentTelemetryVersionFilter
        {
            get => _recentTelemetryVersionFilter;
            set
            {
                if (SetProperty(ref _recentTelemetryVersionFilter, value ?? string.Empty) &&
                    !_suppressRecentTelemetryRefresh)
                {
                    RefreshRecentTelemetryView(resetPage: true);
                    ScheduleRecentTelemetryServerReload();
                }
            }
        }

        public string RecentTelemetryEnvironmentFilter
        {
            get => _recentTelemetryEnvironmentFilter;
            set
            {
                if (SetProperty(ref _recentTelemetryEnvironmentFilter, value ?? string.Empty) &&
                    !_suppressRecentTelemetryRefresh)
                {
                    RefreshRecentTelemetryView(resetPage: true);
                    ScheduleRecentTelemetryServerReload();
                }
            }
        }

        public string RecentTelemetryOperatingSystemFilter
        {
            get => _recentTelemetryOperatingSystemFilter;
            set
            {
                if (SetProperty(ref _recentTelemetryOperatingSystemFilter, value ?? string.Empty) &&
                    !_suppressRecentTelemetryRefresh)
                {
                    RefreshRecentTelemetryView(resetPage: true);
                }
            }
        }

        public string RecentTelemetryCountText
        {
            get => _recentTelemetryCountText;
            private set => SetProperty(ref _recentTelemetryCountText, value ?? string.Empty);
        }

        public bool HasMoreRecentTelemetry
        {
            get => _hasMoreRecentTelemetry;
            private set => SetProperty(ref _hasMoreRecentTelemetry, value);
        }

        public bool CanLoadOlderRecentTelemetry
        {
            get => _canLoadOlderRecentTelemetry;
            private set => SetProperty(ref _canLoadOlderRecentTelemetry, value);
        }

        public string TelemetryRawTotalText
        {
            get => _telemetryRawTotalText;
            private set => SetProperty(ref _telemetryRawTotalText, value ?? string.Empty);
        }

        public string TelemetryCacheStatusText
        {
            get => _telemetryCacheStatusText;
            private set => SetProperty(ref _telemetryCacheStatusText, value ?? string.Empty);
        }

        public string TelemetryTotalMetricLabel
        {
            get => _telemetryTotalMetricLabel;
            private set => SetProperty(ref _telemetryTotalMetricLabel, value ?? string.Empty);
        }

        public string DeveloperPlatformSiteUrl => Settings.DeveloperPlatformSiteUrl;
        public string DeveloperAnnouncementsUrl =>
            Settings.DeveloperPlatformSiteUrl.TrimEnd('/') + "/dashboard/announcements";
        public string DeveloperTelemetryUrl =>
            Settings.DeveloperPlatformSiteUrl.TrimEnd('/') + "/dashboard/telemetry";

        private void InitializeDeveloperPlatformState()
        {
            _developerClient = new DeveloperPlatformClient(Settings.DeveloperPlatformBaseUrl);
        }

        private void OnDeveloperPlatformSettingsChanged()
        {
            _developerClient?.Configure(Settings.DeveloperPlatformBaseUrl);
            OnPropertyChanged(nameof(DeveloperPlatformSiteUrl));
            OnPropertyChanged(nameof(DeveloperAnnouncementsUrl));
            OnPropertyChanged(nameof(DeveloperTelemetryUrl));
        }

        private async Task InitializeDeveloperDataAsync()
        {
            await Task.WhenAll(
                RefreshAnnouncementsCoreAsync(),
                RestoreDeveloperPlatformCoreAsync());
        }

        internal async Task RefreshAnnouncementsAsync(bool showBanner)
        {
            if (IsBusy)
                return;
            BeginBusy(Loc.Get("Busy_RefreshAnnouncements"));
            string error;
            try
            {
                error = await RefreshAnnouncementsCoreAsync();
            }
            finally
            {
                EndBusy();
            }
            if (showBanner)
            {
                if (string.IsNullOrWhiteSpace(error))
                    SetBanner(
                        Loc.Format("Banner_AnnouncementsRefreshed", Announcements.Count),
                        "success");
                else
                    SetBanner(Loc.Format("Banner_ActionFailed", error), "danger");
            }
        }

        internal async Task RefreshDeveloperTelemetryAsync(bool showBanner)
        {
            if (IsBusy)
                return;
            BeginBusy(Loc.Get("Busy_RefreshTelemetry"));
            string error;
            try
            {
                error = IsDeveloperPlatformConnected
                    ? await LoadDeveloperPlatformDataAsync()
                    : await RestoreDeveloperPlatformCoreAsync();
            }
            finally
            {
                EndBusy();
            }
            if (showBanner)
            {
                if (string.IsNullOrWhiteSpace(error))
                    SetBanner(Loc.Get("Banner_TelemetryRefreshed"), "success");
                else
                    SetBanner(Loc.Format("Banner_ActionFailed", error), "warning");
            }
        }

        internal async Task ApplyDeveloperPlatformLoginAsync(
            DeveloperPlatformSession session,
            DeveloperPlatformUser user)
        {
            _developerClient.Configure(Settings.DeveloperPlatformBaseUrl);
            _developerClient.SetCredentials(session?.AccessToken, session?.RefreshToken);
            _developerUser = user;
            string error = await LoadDeveloperPlatformDataAsync();
            if (string.IsNullOrWhiteSpace(error))
            {
                SaveDeveloperPlatformSession();
                SetBanner(
                    Loc.Format(
                        "Banner_DeveloperConnected",
                        string.IsNullOrWhiteSpace(user?.DisplayName)
                            ? Settings.DeveloperServiceName
                            : user.DisplayName),
                    "success");
            }
            else
            {
                SetBanner(Loc.Format("Banner_ActionFailed", error), "danger");
            }
        }

        internal async Task LogoutDeveloperPlatformAsync()
        {
            if (IsBusy)
                return;
            BeginBusy(Loc.Get("Busy_DisconnectDeveloper"));
            try
            {
                _developerClient.ClearCredentials();
                _developerCredentialStore.DeleteToken();
                _developerUser = null;
                _developerSoftware = null;
                ClearTelemetryCollections();
                SetDeveloperDisconnected();
                TelemetryStatusText = Loc.Get("Telemetry_DisconnectedStatus");
                await Task.CompletedTask;
            }
            finally
            {
                EndBusy();
            }
            SetBanner(Loc.Get("Banner_DeveloperDisconnected"), "info");
        }

        private async Task<string> RefreshAnnouncementsCoreAsync()
        {
            try
            {
                List<DeveloperAnnouncement> items =
                    await _developerClient.GetPublishedAnnouncementsAsync(
                        Settings.AnnouncementToken);
                ApplyAnnouncements(items);
                AnnouncementStatusText = Loc.Format(
                    "Announcements_LoadedStatus",
                    Announcements.Count);
                return null;
            }
            catch (Exception ex)
            {
                AnnouncementStatusText = Loc.Format("Announcements_LoadFailed", ex.Message);
                return ex.Message;
            }
        }

        private async Task<string> RestoreDeveloperPlatformCoreAsync()
        {
            if (!_developerCredentialStore.TryReadToken(out string credentialJson))
            {
                SetDeveloperDisconnected();
                TelemetryStatusText = Loc.Get("Telemetry_DisconnectedStatus");
                return null;
            }

            try
            {
                DeveloperPlatformSession session =
                    JsonSerializer.Deserialize<DeveloperPlatformSession>(credentialJson);
                if (session == null)
                    throw new DeveloperPlatformException(
                        "Developer platform credential is invalid.",
                        isAuthenticationFailure: true);
                _developerClient.Configure(Settings.DeveloperPlatformBaseUrl);
                _developerClient.SetCredentials(session.AccessToken, session.RefreshToken);
                _developerUser = await _developerClient.GetCurrentUserAsync();
                string error = await LoadDeveloperPlatformDataAsync();
                SaveDeveloperPlatformSession();
                return error;
            }
            catch (DeveloperPlatformException ex) when (ex.IsAuthenticationFailure)
            {
                _developerClient.ClearCredentials();
                _developerCredentialStore.DeleteToken();
                SetDeveloperDisconnected();
                TelemetryStatusText = Loc.Get("Telemetry_ReconnectRequired");
                return null;
            }
            catch (Exception ex)
            {
                SetDeveloperDisconnected();
                TelemetryStatusText = Loc.Format("Telemetry_LoadFailed", ex.Message);
                return ex.Message;
            }
        }

        private async Task<string> LoadDeveloperPlatformDataAsync()
        {
            if (!_developerClient.HasCredentials)
            {
                SetDeveloperDisconnected();
                TelemetryStatusText = Loc.Get("Telemetry_DisconnectedStatus");
                return null;
            }

            try
            {
                _developerUser ??= await _developerClient.GetCurrentUserAsync();
                string softwareId = Settings.DeveloperSoftwareId;
                var softwareErrors = new List<string>();

                List<DeveloperPlatformSoftware> softwareList = null;
                try
                {
                    softwareList = await _developerClient.GetSoftwaresAsync();
                }
                catch (Exception ex) when (!(ex is DeveloperPlatformException platformEx &&
                                             platformEx.IsAuthenticationFailure))
                {
                    softwareErrors.Add(ex.Message);
                }

                Task<DeveloperTelemetryStats> totalStatsTask =
                    _developerClient.GetTelemetryStatsAsync(softwareId);
                Task<DeveloperTelemetryStats> traceStatsTask =
                    _developerClient.GetTelemetryStatsAsync(
                        softwareId,
                        dataType: "trace");
                Task<List<DeveloperTelemetryIssue>> issuesTask =
                    _developerClient.GetTelemetryIssuesAsync(softwareId);
                Task<DeveloperTelemetryDataBatch> recentTask =
                    _developerClient.GetRecentTelemetryBatchAsync(
                        softwareId,
                        limit: RecentTelemetryFetchLimit);
                await Task.WhenAll(
                    totalStatsTask,
                    traceStatsTask,
                    issuesTask,
                    recentTask);

                DeveloperTelemetryStats totalStats = await totalStatsTask;
                DeveloperTelemetryStats traceStats = await traceStatsTask;
                List<DeveloperTelemetryIssue> issues = await issuesTask;
                DeveloperTelemetryDataBatch recentBatch = await recentTask;
                List<DeveloperTelemetryDataRow> recent = recentBatch.Items;
                _lastTelemetryIssues = issues?.ToList() ??
                                       new List<DeveloperTelemetryIssue>();
                _recentTelemetryNextPage = recentBatch.NextPage;
                _recentTelemetryServerTotalCount = recentBatch.TotalCount;
                TelemetryRawTotalText = Loc.Format(
                    "Telemetry_RawTotal",
                    recentBatch.TotalCount.ToString("N0", CultureInfo.InvariantCulture));
                DateTimeOffset activityCutoff =
                    traceStats.ActivityWindowStart ?? DateTimeOffset.UtcNow.Date.AddDays(-30);
                string[] rawVersions = (traceStats.VersionDistribution ??
                                        new List<TelemetryDistributionItem>())
                    .Select(item => (item.Label ?? string.Empty).Trim())
                    .Where(label => !string.IsNullOrWhiteSpace(label))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();

                async Task<(List<DeveloperTelemetryTraceRecord> Records, string Error)>
                    LoadVersionTraceAsync(string version)
                {
                    for (int attempt = 1; attempt <= 2; attempt++)
                    {
                        try
                        {
                            List<DeveloperTelemetryTraceRecord> records =
                                await _developerClient.GetTelemetryTraceRecordsAsync(
                                    softwareId,
                                    version,
                                    cutoffUtc: activityCutoff);
                            return (records, null);
                        }
                        catch (DeveloperPlatformException ex) when (ex.IsAuthenticationFailure)
                        {
                            throw;
                        }
                        catch (Exception) when (attempt < 2)
                        {
                            // Retry once because the platform occasionally drops a page request.
                        }
                        catch (Exception ex)
                        {
                            return (
                                new List<DeveloperTelemetryTraceRecord>(),
                                ex.Message);
                        }
                    }
                    return (
                        new List<DeveloperTelemetryTraceRecord>(),
                        "Trace request failed.");
                }

                using var traceGate = new SemaphoreSlim(6);
                Task<(List<DeveloperTelemetryTraceRecord> Records, string Error)>[] traceTasks =
                    rawVersions
                    .Select(async version =>
                    {
                        await traceGate.WaitAsync();
                        try
                        {
                            return await LoadVersionTraceAsync(version);
                        }
                        finally
                        {
                            traceGate.Release();
                        }
                    })
                    .ToArray();
                (List<DeveloperTelemetryTraceRecord> Records, string Error)[] traceResults =
                    await Task.WhenAll(traceTasks);
                var traceRecords = new List<DeveloperTelemetryTraceRecord>();
                var traceErrors = new List<string>();
                foreach ((List<DeveloperTelemetryTraceRecord> records, string error)
                         in traceResults)
                {
                    traceRecords.AddRange(records ?? new List<DeveloperTelemetryTraceRecord>());
                    if (!string.IsNullOrWhiteSpace(error))
                        traceErrors.Add(error);
                }
                TelemetryTraceAggregate traceAggregate =
                    TelemetryTraceAggregator.Aggregate(traceRecords);
                _developerSoftware = softwareList?.FirstOrDefault(item =>
                    string.Equals(item.Id, softwareId, StringComparison.OrdinalIgnoreCase)) ??
                    new DeveloperPlatformSoftware
                    {
                        Id = softwareId,
                        Name = Settings.DeveloperServiceName
                    };

                string versionNormalizationNote = ApplyTelemetry(
                    traceStats,
                    issues,
                    recent,
                    traceAggregate,
                    totalStats.TotalCount);
                ApplyDeveloperAccount();
                IsDeveloperPlatformConnected = true;
                string telemetryStatus = softwareErrors.Count == 0
                    ? Loc.Get("Telemetry_SyncedStatus")
                    : Loc.Format("Telemetry_PartialStatus", string.Join(" · ", softwareErrors));
                var statusParts = new List<string> { telemetryStatus };
                if (traceErrors.Count > 0)
                {
                    statusParts.Add(
                        Loc.Format(
                            "Telemetry_TracePartialStatus",
                            traceErrors.Count,
                            traceErrors[0]));
                }
                if (!string.IsNullOrWhiteSpace(versionNormalizationNote))
                    statusParts.Add(versionNormalizationNote);
                TelemetryStatusText = string.Join(" ", statusParts);
                SaveDeveloperPlatformSession();
                await RefreshTelemetryHistoryCacheAsync(softwareId);
                return null;
            }
            catch (DeveloperPlatformException ex) when (ex.IsAuthenticationFailure)
            {
                _developerClient.ClearCredentials();
                _developerCredentialStore.DeleteToken();
                SetDeveloperDisconnected();
                TelemetryStatusText = Loc.Get("Telemetry_ReconnectRequired");
                return ex.Message;
            }
            catch (Exception ex)
            {
                TelemetryStatusText = Loc.Format("Telemetry_LoadFailed", ex.Message);
                return ex.Message;
            }
        }

        private async Task RefreshTelemetryHistoryCacheAsync(string softwareId)
        {
            TelemetryHistorySnapshot snapshot =
                await _telemetryHistoryCache.LoadLatestAsync(softwareId);
            long previousCount = 0;
            if (snapshot != null && snapshot.Entries.Count > 0)
            {
                previousCount = snapshot.Manifest.TotalCount;
                ApplyFullTelemetrySnapshot(softwareId, snapshot);
            }
            if (_isSyncingTelemetryHistory)
                return;
            StartTelemetryHistorySync(
                softwareId,
                incremental: snapshot != null && snapshot.Entries.Count > 0,
                previousCount);
        }

        private void StartTelemetryHistorySync(
            string softwareId,
            bool incremental,
            long previousCount)
        {
            _isSyncingTelemetryHistory = true;
            _telemetryHistorySyncCts?.Cancel();
            _telemetryHistorySyncCts = new CancellationTokenSource();
            CancellationToken cancellationToken = _telemetryHistorySyncCts.Token;
            TelemetryCacheStatusText = Loc.Get(
                incremental
                    ? "Telemetry_HistoryChecking"
                    : "Telemetry_HistorySyncingInitial");
            var progress = new Progress<TelemetryHistorySyncProgress>(value =>
            {
                TelemetryCacheStatusText = Loc.Format(
                    incremental
                        ? "Telemetry_HistoryCheckingNew"
                        : "Telemetry_HistorySyncing",
                    value.Received.ToString("N0", CultureInfo.InvariantCulture),
                    Math.Max(value.Received, value.EstimatedTotal)
                        .ToString("N0", CultureInfo.InvariantCulture));
            });
            _ = RunTelemetryHistorySyncAsync(
                softwareId,
                incremental,
                previousCount,
                progress,
                cancellationToken);
        }

        private async Task RunTelemetryHistorySyncAsync(
            string softwareId,
            bool incremental,
            long previousCount,
            IProgress<TelemetryHistorySyncProgress> progress,
            CancellationToken cancellationToken)
        {
            try
            {
                TelemetryHistorySnapshot snapshot = incremental
                    ? await _telemetryHistoryCache.UpdateLatestAsync(
                        _developerClient,
                        softwareId,
                        progress,
                        cancellationToken)
                    : await _telemetryHistoryCache.SyncAsync(
                        _developerClient,
                        softwareId,
                        progress,
                        cancellationToken);
                if (cancellationToken.IsCancellationRequested || snapshot == null)
                    return;
                ApplyFullTelemetrySnapshot(softwareId, snapshot);
                long added = Math.Max(0, snapshot.Manifest.TotalCount - previousCount);
                if (!incremental || snapshot.Manifest.ChainDepth == 1)
                {
                    TelemetryCacheStatusText = Loc.Format(
                        "Telemetry_HistoryCached",
                        snapshot.Manifest.TotalCount.ToString(
                            "N0",
                            CultureInfo.InvariantCulture),
                        snapshot.Manifest.FetchedAtUtc.ToLocalTime().ToString(
                            "yyyy-MM-dd HH:mm",
                            CultureInfo.InvariantCulture));
                }
                else if (added > 0)
                {
                    TelemetryCacheStatusText = Loc.Format(
                        "Telemetry_HistoryIncremental",
                        added.ToString("N0", CultureInfo.InvariantCulture),
                        snapshot.Manifest.TotalCount.ToString(
                            "N0",
                            CultureInfo.InvariantCulture));
                }
                else
                {
                    TelemetryCacheStatusText = Loc.Format(
                        "Telemetry_HistoryNoChanges",
                        snapshot.Manifest.TotalCount.ToString(
                            "N0",
                            CultureInfo.InvariantCulture));
                }
            }
            catch (OperationCanceledException)
            {
                // Disconnect or a newer sync replaced this operation.
            }
            catch (Exception ex)
            {
                TelemetryCacheStatusText = Loc.Format(
                    "Telemetry_HistorySyncFailed",
                    ex.Message);
            }
            finally
            {
                _isSyncingTelemetryHistory = false;
            }
        }

        private void ApplyFullTelemetrySnapshot(
            string softwareId,
            TelemetryHistorySnapshot snapshot)
        {
            var traceRecords = new List<DeveloperTelemetryTraceRecord>();
            foreach (TelemetryHistoryCacheEntry entry in snapshot.Entries)
            {
                if (!string.Equals(
                        entry.DataType,
                        "trace",
                        StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                traceRecords.Add(new DeveloperTelemetryTraceRecord
                {
                    Version = entry.Version,
                    Channel = entry.Channel,
                    DeviceId = entry.DeviceId,
                    OperatingSystem = entry.OperatingSystem,
                    Timestamp = entry.Timestamp
                });
            }
            TelemetryTraceAggregate aggregate =
                TelemetryTraceAggregator.Aggregate(traceRecords);
            var syntheticStats = new DeveloperTelemetryStats
            {
                TotalCount = snapshot.Manifest.TotalCount,
                UniqueDevices = aggregate.UniqueDeviceCount,
                VersionDistribution = aggregate.Versions
                    .Select(pair => new TelemetryDistributionItem
                    {
                        Label = pair.Key,
                        NumericValue = pair.Value.ReportCount,
                        ValueText = FormatTelemetryValue(pair.Value.ReportCount)
                    })
                    .ToList(),
                EnvironmentDistribution = snapshot.Entries
                    .GroupBy(
                        entry => string.IsNullOrWhiteSpace(entry.Environment)
                            ? "unknown"
                            : entry.Environment,
                        StringComparer.OrdinalIgnoreCase)
                    .Select(group => new TelemetryDistributionItem
                    {
                        Label = group.Key,
                        NumericValue = group.Count(),
                        ValueText = FormatTelemetryValue(group.Count())
                    })
                    .ToList(),
                OsDistribution = aggregate.OperatingSystems
                    .Select(pair => new TelemetryDistributionItem
                    {
                        Label = pair.Key,
                        NumericValue = pair.Value.ReportCount,
                        ValueText = FormatTelemetryValue(pair.Value.ReportCount)
                    })
                    .ToList()
            };

            _useFullHistoryMetrics = true;
            _hasFullRecentTelemetryCache = true;
            _recentTelemetryNextPage = null;
            _recentTelemetryServerTotalCount = snapshot.Manifest.TotalCount;
            TelemetryRawTotalText = Loc.Format(
                "Telemetry_RawTotalCached",
                snapshot.Manifest.TotalCount.ToString(
                    "N0",
                    CultureInfo.InvariantCulture));
            ApplyTelemetry(
                syntheticStats,
                _lastTelemetryIssues,
                Array.Empty<DeveloperTelemetryDataRow>(),
                aggregate,
                snapshot.Manifest.TotalCount);

            string[] releaseTags = Releases
                .Where(release => !release.Draft && !release.IsAlias)
                .Select(release => release.TagName)
                .ToArray();
            var normalizationNotes = new List<string>();
            var cachedRows = new List<TelemetryDataRowViewModel>(
                snapshot.Entries.Count);
            foreach (TelemetryHistoryCacheEntry entry in snapshot.Entries)
            {
                TelemetryVersionMapping mapping =
                    TelemetryVersionNormalizer.Normalize(entry.Version, releaseTags);
                string displayVersion = ResolveTelemetryDisplayVersion(
                    mapping,
                    normalizationNotes);
                var row = new DeveloperTelemetryDataRow
                {
                    Id = entry.Id,
                    DataType = entry.DataType,
                    Version = entry.Version,
                    Environment = entry.Environment,
                    DeviceId = entry.DeviceId,
                    OperatingSystem = entry.OperatingSystem,
                    Channel = entry.Channel,
                    Timestamp = entry.Timestamp,
                    Content = string.Empty,
                    ContentPreview = entry.ContentPreview
                };
                TelemetryHistoryCacheEntry captured = entry;
                Func<string> loader = () => _telemetryHistoryCache.LoadPageContent(
                    softwareId,
                    string.IsNullOrWhiteSpace(captured.SnapshotId)
                        ? snapshot.Manifest.SnapshotId
                        : captured.SnapshotId,
                    captured.Page,
                    captured.PageFile,
                    captured.Id);
                cachedRows.Add(new TelemetryDataRowViewModel(
                    row,
                    displayVersion,
                    loader,
                    entry.ContentPreview,
                    entry.HasDetails));
            }
            _allRecentTelemetry.Clear();
            _allRecentTelemetry.AddRange(cachedRows);
            RebuildRecentTelemetryFilterOptions();
            RefreshRecentTelemetryView(resetPage: true);
        }

        private void ApplyAnnouncements(IReadOnlyList<DeveloperAnnouncement> announcements)
        {
            string selectedId = SelectedAnnouncement?.Id;
            SelectedAnnouncement = null;
            Announcements.Clear();
            foreach (DeveloperAnnouncement announcement in
                     announcements ?? Array.Empty<DeveloperAnnouncement>())
            {
                Announcements.Add(new AnnouncementRowViewModel(announcement));
            }
            SelectedAnnouncement = Announcements.FirstOrDefault(item =>
                                      string.Equals(
                                          item.Id,
                                          selectedId,
                                          StringComparison.OrdinalIgnoreCase)) ??
                                  Announcements.FirstOrDefault();
            string latest = Announcements.FirstOrDefault()?.PublishedText ?? "—";
            AnnouncementSummaryText = Loc.Format(
                "Announcements_Summary",
                Announcements.Count,
                latest);
        }

        private string ApplyTelemetry(
            DeveloperTelemetryStats stats,
            IReadOnlyList<DeveloperTelemetryIssue> issues,
            IReadOnlyList<DeveloperTelemetryDataRow> recent,
            TelemetryTraceAggregate traceAggregate = null,
            long? totalReportCount = null)
        {
            string[] releaseTags = Releases
                .Where(release => !release.Draft && !release.IsAlias)
                .Select(release => release.TagName)
                .ToArray();
            var normalizationNotes = new List<string>();

            VersionDistribution.Clear();
            ChannelDistribution.Clear();
            ChannelSwitchDistribution.Clear();
            EnvironmentDistribution.Clear();
            OsDistribution.Clear();
            var normalizedVersions =
                new Dictionary<string, TelemetryDistributionItem>(StringComparer.OrdinalIgnoreCase);
            var normalizedVersionDevices =
                new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (TelemetryDistributionItem item in stats?.VersionDistribution ??
                     new List<TelemetryDistributionItem>())
            {
                string rawVersion = (item.Label ?? string.Empty).Trim();
                var mapping = TelemetryVersionNormalizer.Normalize(item.Label, releaseTags);
                string displayVersion = ResolveTelemetryDisplayVersion(
                    mapping,
                    normalizationNotes);
                if (!normalizedVersions.TryGetValue(displayVersion, out TelemetryDistributionItem combined))
                {
                    combined = new TelemetryDistributionItem
                    {
                        Label = displayVersion,
                        SortVersion = mapping.SortVersion,
                        NumericValue = 0,
                        Channel = mapping.Channel
                    };
                    normalizedVersions[displayVersion] = combined;
                }

                if (traceAggregate != null &&
                    traceAggregate.Versions.TryGetValue(
                        TelemetryTraceAggregator.NormalizeVersion(rawVersion),
                        out TelemetryDeviceGroup versionGroup))
                {
                    combined.NumericValue += versionGroup.ReportCount;
                    combined.HasUniqueDeviceData = true;
                    if (!normalizedVersionDevices.TryGetValue(
                            displayVersion,
                            out HashSet<string> deviceIds))
                    {
                        deviceIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                        normalizedVersionDevices[displayVersion] = deviceIds;
                    }
                    foreach (string deviceId in versionGroup.DeviceIds)
                        deviceIds.Add(deviceId);
                }
                else
                {
                    combined.NumericValue += item.NumericValue;
                    if (item.HasUniqueDeviceData)
                    {
                        combined.HasUniqueDeviceData = true;
                        combined.UniqueDeviceCount += item.UniqueDeviceCount;
                    }
                }
            }

            foreach (KeyValuePair<string, HashSet<string>> pair in normalizedVersionDevices)
            {
                if (normalizedVersions.TryGetValue(
                        pair.Key,
                        out TelemetryDistributionItem item))
                {
                    item.UniqueDeviceCount = pair.Value.Count;
                }
            }

            double numericTotal = normalizedVersions.Values.Sum(item => item.NumericValue);
            double versionDeviceTotal = normalizedVersions.Values
                .Where(item => item.HasUniqueDeviceData)
                .Sum(item => Math.Max(0d, item.UniqueDeviceCount));
            foreach (TelemetryDistributionItem item in normalizedVersions.Values)
            {
                if (item.HasUniqueDeviceData)
                {
                    item.ValueText = Loc.Format(
                        "Telemetry_UniqueDevicesShort",
                        FormatTelemetryValue(item.UniqueDeviceCount));
                    item.SecondaryText = Loc.Format(
                        "Telemetry_ReportCountShort",
                        FormatTelemetryValue(item.NumericValue));
                    item.SharePercent = versionDeviceTotal > 0
                        ? Math.Clamp(item.UniqueDeviceCount / versionDeviceTotal * 100d, 0, 100)
                        : 0;
                }
                else
                {
                    item.ValueText = Loc.Format(
                        "Telemetry_ReportCountShort",
                        FormatTelemetryValue(item.NumericValue));
                    item.SecondaryText = string.Empty;
                    item.SharePercent = numericTotal > 0
                        ? Math.Clamp(item.NumericValue / numericTotal * 100d, 0, 100)
                        : 0;
                }
            }

            var versionComparer = Comparer<string>.Create(
                TelemetryVersionNormalizer.CompareVersions);
            foreach (TelemetryDistributionItem item in normalizedVersions.Values
                         .OrderByDescending(entry =>
                             string.IsNullOrWhiteSpace(entry.SortVersion)
                                 ? entry.Label
                                 : entry.SortVersion,
                             versionComparer))
            {
                VersionDistribution.Add(item);
            }

            var channelItems =
                new Dictionary<string, TelemetryDistributionItem>(StringComparer.OrdinalIgnoreCase);
            if (traceAggregate != null)
            {
                foreach (string channel in new[] { "stable", "beta", "preview" })
                {
                    traceAggregate.Channels.TryGetValue(
                        channel,
                        out TelemetryDeviceGroup group);
                    channelItems[channel] = new TelemetryDistributionItem
                    {
                        Label = FormatTelemetryChannelLabel(channel),
                        Channel = channel,
                        NumericValue = group?.ReportCount ?? 0,
                        UniqueDeviceCount =
                            traceAggregate.GetLatestChannelDeviceCount(channel),
                        HasUniqueDeviceData = true
                    };
                }
                int unknownLatestCount =
                    traceAggregate.GetLatestChannelDeviceCount("unknown");
                if (traceAggregate.Channels.TryGetValue(
                        "unknown",
                        out TelemetryDeviceGroup unknownChannel) &&
                    (unknownChannel.ReportCount > 0 || unknownLatestCount > 0))
                {
                    channelItems["unknown"] = new TelemetryDistributionItem
                    {
                        Label = FormatTelemetryChannelLabel("unknown"),
                        Channel = "unknown",
                        NumericValue = unknownChannel.ReportCount,
                        UniqueDeviceCount = unknownLatestCount,
                        HasUniqueDeviceData = true
                    };
                }
            }
            else
            {
                foreach (TelemetryDistributionItem item in stats?.ChannelDistribution ??
                         new List<TelemetryDistributionItem>())
                {
                    string channel = TelemetryTraceAggregator.NormalizeChannel(item.Channel);
                    if (channel == "unknown")
                        channel = TelemetryTraceAggregator.NormalizeChannel(item.Label);
                    if (!channelItems.TryGetValue(
                            channel,
                            out TelemetryDistributionItem combined))
                    {
                        combined = new TelemetryDistributionItem
                        {
                            Label = FormatTelemetryChannelLabel(channel),
                            Channel = channel,
                            NumericValue = 0,
                            HasUniqueDeviceData = item.HasUniqueDeviceData
                        };
                        channelItems[channel] = combined;
                    }
                    combined.NumericValue += item.NumericValue;
                    combined.UniqueDeviceCount += item.UniqueDeviceCount;
                    combined.HasUniqueDeviceData |=
                        item.HasUniqueDeviceData || item.UniqueDeviceCount > 0;
                }
                foreach (string channel in new[] { "stable", "beta", "preview" })
                {
                    if (!channelItems.ContainsKey(channel))
                    {
                        channelItems[channel] = new TelemetryDistributionItem
                        {
                            Label = FormatTelemetryChannelLabel(channel),
                            Channel = channel,
                            HasUniqueDeviceData = true
                        };
                    }
                }
            }

            double channelDeviceTotal = channelItems.Values
                .Where(item => item.HasUniqueDeviceData)
                .Sum(item => Math.Max(0d, item.UniqueDeviceCount));
            foreach (string channel in new[] { "stable", "beta", "preview", "unknown" })
            {
                if (!channelItems.TryGetValue(channel, out TelemetryDistributionItem item))
                    continue;
                item.ValueText = FormatTelemetryValue(item.UniqueDeviceCount);
                item.SecondaryText = Loc.Format(
                    "Telemetry_ReportCountShort",
                    FormatTelemetryValue(item.NumericValue));
                item.SharePercent = channelDeviceTotal > 0
                    ? Math.Clamp(item.UniqueDeviceCount / channelDeviceTotal * 100d, 0, 100)
                    : 0;
                ChannelDistribution.Add(item);
            }

            TelemetryChannelSwitchSummary switchSummary =
                traceAggregate?.GetChannelSwitchSummary();
            int switcherCount = switchSummary?.SwitcherCount ??
                                stats?.ChannelSwitcherCount ??
                                0;
            IEnumerable<KeyValuePair<string, int>> transitionCounts =
                switchSummary != null
                    ? switchSummary.LatestTransitions
                    : (stats?.ChannelTransitions ??
                       new List<TelemetryDistributionItem>())
                    .Select(item => new KeyValuePair<string, int>(
                        item.Label,
                        (int)Math.Max(0, Math.Round(item.NumericValue))));
            foreach (KeyValuePair<string, int> pair in transitionCounts
                         .Where(pair => pair.Value > 0)
                         .OrderByDescending(pair => pair.Value)
                         .ThenBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase))
            {
                ChannelSwitchDistribution.Add(new TelemetryDistributionItem
                {
                    Label = FormatTelemetryChannelSwitchLabel(pair.Key),
                    ValueText = Loc.Format(
                        "Telemetry_UniqueDevicesShort",
                        pair.Value.ToString("N0", CultureInfo.InvariantCulture)),
                    NumericValue = pair.Value,
                    Channel = ResolveChannelTransitionTarget(pair.Key)
                });
            }
            HasChannelSwitches = ChannelSwitchDistribution.Count > 0;
            ChannelSwitcherCountText = Loc.Format(
                "Telemetry_ChannelSwitcherCount",
                switcherCount.ToString("N0", CultureInfo.InvariantCulture));

            var osItems =
                new Dictionary<string, TelemetryDistributionItem>(StringComparer.OrdinalIgnoreCase);
            foreach (TelemetryDistributionItem item in stats?.OsDistribution ??
                     new List<TelemetryDistributionItem>())
            {
                string osName = TelemetryTraceAggregator.NormalizeOperatingSystem(item.Label);
                if (!osItems.TryGetValue(osName, out TelemetryDistributionItem combined))
                {
                    combined = new TelemetryDistributionItem
                    {
                        Label = osName == "unknown"
                            ? Loc.Get("Telemetry_UnknownOperatingSystem")
                            : osName,
                        NumericValue = 0,
                        HasUniqueDeviceData = item.HasUniqueDeviceData
                    };
                    osItems[osName] = combined;
                }
                combined.NumericValue += item.NumericValue;
                combined.UniqueDeviceCount += item.UniqueDeviceCount;
                combined.HasUniqueDeviceData |=
                    item.HasUniqueDeviceData || item.UniqueDeviceCount > 0;
            }
            if (traceAggregate != null)
            {
                foreach (KeyValuePair<string, TelemetryDeviceGroup> pair in
                         traceAggregate.OperatingSystems)
                {
                    if (!osItems.TryGetValue(pair.Key, out TelemetryDistributionItem item))
                    {
                        item = new TelemetryDistributionItem
                        {
                            Label = pair.Key == "unknown"
                                ? Loc.Get("Telemetry_UnknownOperatingSystem")
                                : pair.Key
                        };
                        osItems[pair.Key] = item;
                    }
                    item.UniqueDeviceCount = pair.Value.UniqueDeviceCount;
                    item.HasUniqueDeviceData = true;
                }
            }

            double osDeviceTotal = osItems.Values
                .Where(item => item.HasUniqueDeviceData)
                .Sum(item => Math.Max(0d, item.UniqueDeviceCount));
            double osReportTotal = osItems.Values.Sum(item => item.NumericValue);
            foreach (TelemetryDistributionItem item in osItems.Values
                         .OrderByDescending(entry =>
                             entry.HasUniqueDeviceData ? entry.UniqueDeviceCount : 0)
                         .ThenByDescending(entry => entry.NumericValue)
                         .ThenBy(entry => entry.Label, StringComparer.OrdinalIgnoreCase))
            {
                if (item.HasUniqueDeviceData)
                {
                    item.ValueText = Loc.Format(
                        "Telemetry_UniqueDevicesShort",
                        FormatTelemetryValue(item.UniqueDeviceCount));
                    item.SecondaryText = Loc.Format(
                        "Telemetry_ReportCountShort",
                        FormatTelemetryValue(item.NumericValue));
                    item.SharePercent = osDeviceTotal > 0
                        ? Math.Clamp(item.UniqueDeviceCount / osDeviceTotal * 100d, 0, 100)
                        : 0;
                }
                else
                {
                    item.ValueText = Loc.Format(
                        "Telemetry_ReportCountShort",
                        FormatTelemetryValue(item.NumericValue));
                    item.SecondaryText = string.Empty;
                    item.SharePercent = osReportTotal > 0
                        ? Math.Clamp(item.NumericValue / osReportTotal * 100d, 0, 100)
                        : 0;
                }
                OsDistribution.Add(item);
            }

            double environmentTotal = (stats?.EnvironmentDistribution ??
                                       new List<TelemetryDistributionItem>())
                .Sum(item => Math.Max(0d, item.NumericValue));
            foreach (TelemetryDistributionItem item in stats?.EnvironmentDistribution ??
                     new List<TelemetryDistributionItem>())
            {
                item.ValueText = Loc.Format(
                    "Telemetry_ReportCountShort",
                    FormatTelemetryValue(item.NumericValue));
                item.SecondaryText = string.Empty;
                item.SharePercent = environmentTotal > 0
                    ? Math.Clamp(item.NumericValue / environmentTotal * 100d, 0, 100)
                    : 0;
                EnvironmentDistribution.Add(item);
            }

            TelemetryIssues.Clear();
            foreach (DeveloperTelemetryIssue issue in
                     issues ?? Array.Empty<DeveloperTelemetryIssue>())
            {
                TelemetryIssues.Add(new TelemetryIssueRowViewModel(issue));
            }

            _allRecentTelemetry.Clear();
            foreach (DeveloperTelemetryDataRow row in
                     recent ?? Array.Empty<DeveloperTelemetryDataRow>())
            {
                var mapping = TelemetryVersionNormalizer.Normalize(row.Version, releaseTags);
                string displayVersion = ResolveTelemetryDisplayVersion(
                    mapping,
                    normalizationNotes);
                _allRecentTelemetry.Add(new TelemetryDataRowViewModel(row, displayVersion));
            }
            RebuildRecentTelemetryFilterOptions();
            RefreshRecentTelemetryView(resetPage: true);

            long reportCount =
                totalReportCount ?? stats?.TotalCount ?? traceAggregate?.ReportCount ?? 0;
            long uniqueDeviceCount =
                traceAggregate?.UniqueDeviceCount ?? stats?.UniqueDevices ?? 0;
            TelemetryTotalText = reportCount.ToString("N0", CultureInfo.InvariantCulture);
            TelemetryUniqueDevicesText =
                uniqueDeviceCount.ToString("N0", CultureInfo.InvariantCulture);
            TelemetryIssueCountText =
                TelemetryIssues.Count.ToString("N0", CultureInfo.InvariantCulture);
            TelemetryTotalMetricLabel = Loc.Get(
                _useFullHistoryMetrics
                    ? "Telemetry_MetricArchiveTotal"
                    : "Telemetry_MetricTotal");
            TelemetrySummaryText = Loc.Format(
                _useFullHistoryMetrics
                    ? "Telemetry_SummaryFullHistory"
                    : "Telemetry_Summary",
                TelemetryTotalText,
                TelemetryUniqueDevicesText,
                TelemetryIssueCountText);
            List<string> distinctNotes = normalizationNotes
                .Where(note => !string.IsNullOrWhiteSpace(note))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            return distinctNotes.Count == 0
                ? string.Empty
                : Loc.Format(
                    "Telemetry_HistoricalVersionNormalized",
                    string.Join("；", distinctNotes));
        }

        private void RebuildRecentTelemetryFilterOptions()
        {
            _suppressRecentTelemetryRefresh = true;
            string allLabel = Loc.Get("Telemetry_FilterAll");

            RecentTelemetryTypeOptions.Clear();
            RecentTelemetryTypeOptions.Add(new TelemetryFilterOption(string.Empty, allLabel));
            foreach (string dataType in _allRecentTelemetry
                         .Select(row => row.DataType)
                         .Where(value => !string.IsNullOrWhiteSpace(value))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(value => value == "trace" ? 0 : value == "log" ? 1 : 2)
                         .ThenBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                RecentTelemetryTypeOptions.Add(
                    new TelemetryFilterOption(dataType, dataType));
            }

            RecentTelemetryVersionOptions.Clear();
            RecentTelemetryVersionOptions.Add(new TelemetryFilterOption(string.Empty, allLabel));
            var versionComparer = Comparer<string>.Create(
                TelemetryVersionNormalizer.CompareVersions);
            foreach (var versionOption in _allRecentTelemetry
                         .Where(row => !string.IsNullOrWhiteSpace(row.Version))
                         .GroupBy(row => row.Version, StringComparer.OrdinalIgnoreCase)
                         .Select(group => new
                         {
                             Label = group.Key,
                             Value = group
                                 .Select(row => row.RawVersion)
                                 .FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ??
                                 group.Key
                         })
                         .OrderByDescending(item => item.Label, versionComparer))
            {
                RecentTelemetryVersionOptions.Add(
                    new TelemetryFilterOption(versionOption.Value, versionOption.Label));
            }

            RecentTelemetryEnvironmentOptions.Clear();
            RecentTelemetryEnvironmentOptions.Add(new TelemetryFilterOption(string.Empty, allLabel));
            foreach (string environment in _allRecentTelemetry
                         .Select(row => row.Environment)
                         .Where(value => !string.IsNullOrWhiteSpace(value))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(value => value, StringComparer.OrdinalIgnoreCase))
            {
                RecentTelemetryEnvironmentOptions.Add(
                    new TelemetryFilterOption(environment, environment));
            }

            RecentTelemetryOperatingSystemOptions.Clear();
            RecentTelemetryOperatingSystemOptions.Add(new TelemetryFilterOption(string.Empty, allLabel));
            foreach (string operatingSystem in _allRecentTelemetry
                         .Select(row => row.OperatingSystem)
                         .Where(value => !string.IsNullOrWhiteSpace(value))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderByDescending(value => value, StringComparer.OrdinalIgnoreCase))
            {
                RecentTelemetryOperatingSystemOptions.Add(
                    new TelemetryFilterOption(operatingSystem, operatingSystem));
            }

            _recentTelemetryDeviceFilter = string.Empty;
            _recentTelemetryTimeFilter = "all";
            _recentTelemetryDataTypeFilter = string.Empty;
            _recentTelemetryVersionFilter = string.Empty;
            _recentTelemetryEnvironmentFilter = string.Empty;
            _recentTelemetryOperatingSystemFilter = string.Empty;
            OnPropertyChanged(nameof(RecentTelemetryDeviceFilter));
            OnPropertyChanged(nameof(RecentTelemetryTimeFilter));
            OnPropertyChanged(nameof(RecentTelemetryDataTypeFilter));
            OnPropertyChanged(nameof(RecentTelemetryVersionFilter));
            OnPropertyChanged(nameof(RecentTelemetryEnvironmentFilter));
            OnPropertyChanged(nameof(RecentTelemetryOperatingSystemFilter));
            _suppressRecentTelemetryRefresh = false;
        }

        private void RefreshRecentTelemetryView(bool resetPage)
        {
            if (resetPage)
                _recentTelemetryVisibleCount = RecentTelemetryPageSize;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            List<TelemetryDataRowViewModel> matched = _allRecentTelemetry
                .Where(row => MatchesRecentTelemetryFilter(
                    row,
                    _recentTelemetryDeviceFilter,
                    _recentTelemetryTimeFilter,
                    _recentTelemetryDataTypeFilter,
                    _recentTelemetryVersionFilter,
                    _recentTelemetryEnvironmentFilter,
                    _recentTelemetryOperatingSystemFilter,
                    now))
                .ToList();

            RecentTelemetry.Clear();
            foreach (TelemetryDataRowViewModel row in matched.Take(_recentTelemetryVisibleCount))
                RecentTelemetry.Add(row);

            long platformMatchCount = _hasFullRecentTelemetryCache
                ? matched.Count
                : _recentTelemetryServerTotalCount;
            RecentTelemetryCountText = Loc.Format(
                "Telemetry_RecentCount",
                RecentTelemetry.Count,
                matched.Count,
                _allRecentTelemetry.Count,
                platformMatchCount);
            HasMoreRecentTelemetry = RecentTelemetry.Count < matched.Count;
            CanLoadOlderRecentTelemetry =
                !_hasFullRecentTelemetryCache && _recentTelemetryNextPage.HasValue;
        }

        internal void LoadMoreRecentTelemetry()
        {
            if (!HasMoreRecentTelemetry)
                return;
            _recentTelemetryVisibleCount += RecentTelemetryPageSize;
            RefreshRecentTelemetryView(resetPage: false);
        }

        internal async Task LoadOlderRecentTelemetryAsync()
        {
            if (!_recentTelemetryNextPage.HasValue ||
                _hasFullRecentTelemetryCache ||
                IsDemoMode ||
                !IsDeveloperPlatformConnected ||
                _developerClient == null)
            {
                return;
            }
            try
            {
                DeveloperTelemetryDataBatch batch =
                    await _developerClient.GetRecentTelemetryBatchAsync(
                        Settings.DeveloperSoftwareId,
                        limit: RecentTelemetryFetchLimit,
                        startPage: _recentTelemetryNextPage.Value,
                        dataType: _recentTelemetryDataTypeFilter,
                        version: _recentTelemetryVersionFilter,
                        environment: _recentTelemetryEnvironmentFilter,
                        search: _recentTelemetryDeviceFilter);
                var knownIds = new HashSet<string>(
                    _allRecentTelemetry
                        .Select(row => row.Id)
                        .Where(id => !string.IsNullOrWhiteSpace(id)),
                    StringComparer.OrdinalIgnoreCase);
                foreach (DeveloperTelemetryDataRow row in batch.Items)
                {
                    if (!string.IsNullOrWhiteSpace(row.Id) && !knownIds.Add(row.Id))
                        continue;
                    _allRecentTelemetry.Add(CreateRecentTelemetryRow(row));
                }
                _recentTelemetryNextPage = batch.NextPage;
                _recentTelemetryServerTotalCount = batch.TotalCount;
                RefreshRecentTelemetryView(resetPage: false);
            }
            catch (Exception ex)
            {
                TelemetryStatusText = Loc.Format("Telemetry_RecentLoadFailed", ex.Message);
            }
        }

        private void ScheduleRecentTelemetryServerReload()
        {
            if (_suppressRecentTelemetryRefresh ||
                _hasFullRecentTelemetryCache ||
                IsDemoMode ||
                !IsDeveloperPlatformConnected ||
                _developerClient == null)
            {
                return;
            }
            _recentTelemetryReloadCts?.Cancel();
            _recentTelemetryReloadCts = new CancellationTokenSource();
            _ = ReloadRecentTelemetryFromServerAsync(_recentTelemetryReloadCts.Token);
        }

        private async Task ReloadRecentTelemetryFromServerAsync(
            CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(350, cancellationToken);
                DeveloperTelemetryDataBatch batch =
                    await _developerClient.GetRecentTelemetryBatchAsync(
                        Settings.DeveloperSoftwareId,
                        limit: RecentTelemetryFetchLimit,
                        startPage: 1,
                        dataType: _recentTelemetryDataTypeFilter,
                        version: _recentTelemetryVersionFilter,
                        environment: _recentTelemetryEnvironmentFilter,
                        search: _recentTelemetryDeviceFilter,
                        cancellationToken: cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                    return;
                _allRecentTelemetry.Clear();
                foreach (DeveloperTelemetryDataRow row in batch.Items)
                    _allRecentTelemetry.Add(CreateRecentTelemetryRow(row));
                _recentTelemetryNextPage = batch.NextPage;
                _recentTelemetryServerTotalCount = batch.TotalCount;
                RefreshRecentTelemetryView(resetPage: true);
            }
            catch (OperationCanceledException)
            {
                // A newer filter value superseded this request.
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested)
                    TelemetryStatusText = Loc.Format("Telemetry_RecentFilterFailed", ex.Message);
            }
        }

        private TelemetryDataRowViewModel CreateRecentTelemetryRow(
            DeveloperTelemetryDataRow row)
        {
            string[] releaseTags = Releases
                .Where(release => !release.Draft && !release.IsAlias)
                .Select(release => release.TagName)
                .ToArray();
            var notes = new List<string>();
            TelemetryVersionMapping mapping =
                TelemetryVersionNormalizer.Normalize(row.Version, releaseTags);
            string displayVersion = ResolveTelemetryDisplayVersion(mapping, notes);
            return new TelemetryDataRowViewModel(row, displayVersion);
        }

        internal static bool MatchesRecentTelemetryFilter(
            TelemetryDataRowViewModel row,
            string deviceFilter,
            string timeFilter,
            string dataTypeFilter,
            string versionFilter,
            string environmentFilter,
            string operatingSystemFilter,
            DateTimeOffset now)
        {
            if (row == null)
                return false;
            if (!string.IsNullOrWhiteSpace(dataTypeFilter) &&
                !string.Equals(row.DataType, dataTypeFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(versionFilter) &&
                !string.Equals(row.Version, versionFilter, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(row.RawVersion, versionFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(environmentFilter) &&
                !string.Equals(
                    row.Environment,
                    environmentFilter,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            if (!string.IsNullOrWhiteSpace(operatingSystemFilter) &&
                !string.Equals(
                    row.OperatingSystem,
                    operatingSystemFilter,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string timeKey = (timeFilter ?? "all").Trim().ToLowerInvariant();
            if (timeKey != "all")
            {
                TimeSpan? window = timeKey switch
                {
                    "30m" => TimeSpan.FromMinutes(30),
                    "1h" => TimeSpan.FromHours(1),
                    "6h" => TimeSpan.FromHours(6),
                    "24h" => TimeSpan.FromHours(24),
                    "7d" => TimeSpan.FromDays(7),
                    _ => null
                };
                if (window.HasValue &&
                    (!row.Timestamp.HasValue ||
                     row.Timestamp.Value.ToUniversalTime() < now.ToUniversalTime() - window.Value))
                {
                    return false;
                }
            }

            string query = (deviceFilter ?? string.Empty).Trim();
            if (query.Length == 0)
                return true;
            return Contains(row.DeviceId, query) ||
                   Contains(row.Version, query) ||
                   Contains(row.Environment, query) ||
                   Contains(row.OperatingSystem, query) ||
                   Contains(row.DataType, query) ||
                   Contains(row.ContentPreview, query);
        }

        private static bool Contains(string value, string query)
        {
            return !string.IsNullOrWhiteSpace(value) &&
                   value.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static string FormatTelemetryChannelLabel(string channel)
        {
            return channel switch
            {
                "stable" => Loc.Get("Channel_Stable"),
                "beta" => Loc.Get("Channel_Beta"),
                "preview" => Loc.Get("Channel_Preview"),
                _ => Loc.Get("Telemetry_UnknownChannel")
            };
        }

        private static string FormatTelemetryChannelSwitchLabel(string transition)
        {
            string[] parts = (transition ?? string.Empty).Split(
                '>',
                StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2
                ? FormatTelemetryChannelLabel(parts[0]) +
                  " \u2192 " +
                  FormatTelemetryChannelLabel(parts[1])
                : transition ?? string.Empty;
        }

        private static string ResolveChannelTransitionTarget(string transition)
        {
            string[] parts = (transition ?? string.Empty).Split(
                '>',
                StringSplitOptions.RemoveEmptyEntries);
            return parts.Length == 2 ? parts[1] : "unknown";
        }

        private static string ResolveTelemetryDisplayVersion(
            TelemetryVersionMapping mapping,
            List<string> normalizationNotes)
        {
            if (mapping.WasNormalized)
            {
                normalizationNotes.Add(
                    mapping.OriginalVersion + " → " + mapping.DisplayVersion);
                return mapping.DisplayVersion;
            }
            if (mapping.IsAmbiguous)
            {
                normalizationNotes.Add(
                    Loc.Format("Telemetry_HistoricalMergedNote", mapping.OriginalVersion));
                return Loc.Format(
                    "Telemetry_HistoricalMergedVersion",
                    mapping.OriginalVersion);
            }
            return string.IsNullOrWhiteSpace(mapping.DisplayVersion)
                ? mapping.OriginalVersion
                : mapping.DisplayVersion;
        }

        private static string FormatTelemetryValue(double value)
        {
            return Math.Abs(value - Math.Round(value)) < 0.001
                ? ((long)Math.Round(value)).ToString("N0", CultureInfo.InvariantCulture)
                : value.ToString("F1", CultureInfo.InvariantCulture);
        }

        private void ApplyDeveloperAccount()
        {
            string displayName = string.IsNullOrWhiteSpace(_developerUser?.DisplayName)
                ? Loc.Get("Telemetry_ConnectedAccount")
                : _developerUser.DisplayName;
            string detail = !string.IsNullOrWhiteSpace(_developerUser?.Email)
                ? _developerUser.Email
                : _developerUser?.Username ?? Settings.DeveloperPlatformBaseUrl;
            DeveloperAccountTitle = displayName;
            DeveloperAccountSubtitle = detail;
            DeveloperSoftwareText = Loc.Format(
                "Telemetry_SoftwareStatus",
                string.IsNullOrWhiteSpace(_developerSoftware?.Name)
                    ? Settings.DeveloperServiceName
                    : _developerSoftware.Name,
                _developerSoftware?.Id ?? Settings.DeveloperSoftwareId);
        }

        private void SetDeveloperDisconnected()
        {
            IsDeveloperPlatformConnected = false;
            DeveloperAccountTitle = Loc.Get("Telemetry_NotConnected");
            DeveloperAccountSubtitle = Loc.Get("Telemetry_ConnectHint");
            DeveloperSoftwareText = string.Empty;
            TelemetrySummaryText = Loc.Get("Telemetry_DisconnectedSummary");
            TelemetryTotalText = "0";
            TelemetryUniqueDevicesText = "0";
            TelemetryIssueCountText = "0";
            ClearTelemetryCollections();
        }

        private void ClearTelemetryCollections()
        {
            _telemetryHistorySyncCts?.Cancel();
            _hasFullRecentTelemetryCache = false;
            _isSyncingTelemetryHistory = false;
            _useFullHistoryMetrics = false;
            VersionDistribution.Clear();
            ChannelDistribution.Clear();
            ChannelSwitchDistribution.Clear();
            EnvironmentDistribution.Clear();
            OsDistribution.Clear();
            TelemetryIssues.Clear();
            _allRecentTelemetry.Clear();
            RecentTelemetry.Clear();
            _suppressRecentTelemetryRefresh = true;
            _recentTelemetryReloadCts?.Cancel();
            RecentTelemetryTypeOptions.Clear();
            RecentTelemetryVersionOptions.Clear();
            RecentTelemetryEnvironmentOptions.Clear();
            RecentTelemetryOperatingSystemOptions.Clear();
            _recentTelemetryDeviceFilter = string.Empty;
            _recentTelemetryTimeFilter = "all";
            _recentTelemetryDataTypeFilter = string.Empty;
            _recentTelemetryVersionFilter = string.Empty;
            _recentTelemetryEnvironmentFilter = string.Empty;
            _recentTelemetryOperatingSystemFilter = string.Empty;
            OnPropertyChanged(nameof(RecentTelemetryDeviceFilter));
            OnPropertyChanged(nameof(RecentTelemetryTimeFilter));
            OnPropertyChanged(nameof(RecentTelemetryDataTypeFilter));
            OnPropertyChanged(nameof(RecentTelemetryVersionFilter));
            OnPropertyChanged(nameof(RecentTelemetryEnvironmentFilter));
            OnPropertyChanged(nameof(RecentTelemetryOperatingSystemFilter));
            _suppressRecentTelemetryRefresh = false;
            _recentTelemetryVisibleCount = RecentTelemetryPageSize;
            _recentTelemetryNextPage = null;
            _recentTelemetryServerTotalCount = 0;
            HasMoreRecentTelemetry = false;
            CanLoadOlderRecentTelemetry = false;
            TelemetryRawTotalText = string.Empty;
            TelemetryCacheStatusText = string.Empty;
            TelemetryTotalMetricLabel = Loc.Get("Telemetry_MetricTotal");
            ChannelSwitcherCountText = string.Empty;
            HasChannelSwitches = false;
            RecentTelemetryCountText = Loc.Format("Telemetry_RecentCount", 0, 0, 0, 0);
        }

        private void SaveDeveloperPlatformSession()
        {
            try
            {
                DeveloperPlatformSession session = _developerClient.GetSession();
                if (string.IsNullOrWhiteSpace(session.AccessToken) &&
                    string.IsNullOrWhiteSpace(session.RefreshToken))
                {
                    _developerCredentialStore.DeleteToken();
                    return;
                }
                _developerCredentialStore.WriteToken(JsonSerializer.Serialize(session));
            }
            catch
            {
                // Session persistence is best-effort; the active session remains in memory.
            }
        }

        private void ApplyDeveloperDemoData(DemoDataState state)
        {
            ApplyAnnouncements(state.Announcements);
            AnnouncementStatusText = Loc.Get("Announcements_DemoStatus");
            _developerUser = new DeveloperPlatformUser
            {
                Id = "demo",
                Username = "demo-maintainer",
                Name = "Demo Maintainer",
                Email = "maintainer@example.invalid"
            };
            _developerSoftware = new DeveloperPlatformSoftware
            {
                Id = Settings.DeveloperSoftwareId,
                Name = Settings.DeveloperServiceName,
                Role = "owner"
            };
            _recentTelemetryNextPage = null;
            _recentTelemetryServerTotalCount = state.RecentTelemetry.Count;
            _useFullHistoryMetrics = false;
            _hasFullRecentTelemetryCache = false;
            TelemetryRawTotalText = Loc.Format("Telemetry_RawTotal", "82,579");
            TelemetryCacheStatusText = string.Empty;
            TelemetryTotalMetricLabel = Loc.Get("Telemetry_MetricTotal");
            ApplyTelemetry(state.TelemetryStats, state.TelemetryIssues, state.RecentTelemetry);
            ApplyDeveloperAccount();
            IsDeveloperPlatformConnected = true;
            TelemetryStatusText = Loc.Get("Telemetry_DemoStatus");
        }
    }
}
