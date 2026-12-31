using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Data;
using Ink_Canvas.Helpers;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.ViewModels
{
    internal sealed partial class MainViewModel : ObservableObject
    {
        private readonly bool _demoMode;
        private readonly List<AsyncRelayCommand> _policyCommands = new List<AsyncRelayCommand>();
        private readonly List<RelayCommand> _plainPolicyCommands = new List<RelayCommand>();
        private ReleaseLaunchService _launchService;
        private GitHubUser _currentUser;
        private ReleaseRowViewModel _selectedRelease;
        private PolicyFileItemViewModel _selectedPolicyFile;
        private string _selectedPage = "Releases";
        private string _searchText = string.Empty;
        private string _releaseFilterKey = "all";
        private bool _isBusy;
        private string _busyText = string.Empty;
        private string _bannerMessage = string.Empty;
        private string _bannerTone = "info";
        private bool _hasBanner;
        private string _releaseSummaryText = string.Empty;
        private string _workflowSummaryText = string.Empty;
        private string _policySummaryText = string.Empty;

        internal MainViewModel(
            GitHubApiClient api,
            GitHubAuthService auth,
            CredentialStore credentialStore,
            ReleaseManagerSettingsStore settingsStore,
            bool demoMode)
        {
            Api = api;
            Auth = auth;
            Credentials = credentialStore;
            SettingsStore = settingsStore;
            _demoMode = demoMode;
            Settings = settingsStore.Load();
            _launchService = new ReleaseLaunchService(Api, Settings);
            InitializeDeveloperPlatformState();

            Releases = new ObservableCollection<ReleaseRowViewModel>();
            ReleasesView = CollectionViewSource.GetDefaultView(Releases);
            ReleasesView.Filter = FilterRelease;
            WorkflowRuns = new ObservableCollection<WorkflowRunRowViewModel>();
            PolicyFiles = new ObservableCollection<PolicyFileItemViewModel>();

            AddStepCommand = Track(new RelayCommand(
                () => CurrentPolicy?.AddStep(),
                () => CurrentPolicy?.CanEdit == true));
            DuplicateStepCommand = Track(new RelayCommand<PolicyStepEditor>(
                step => CurrentPolicy?.DuplicateStep(step),
                step => CurrentPolicy?.CanEdit == true && step != null));
            RemoveStepCommand = Track(new RelayCommand<PolicyStepEditor>(
                step => CurrentPolicy?.RemoveStep(step),
                step => CurrentPolicy?.CanEdit == true && step != null));
            AddPackageCommand = Track(new RelayCommand(
                () => CurrentPolicy?.AddPackage(),
                () => CurrentPolicy?.CanEdit == true));
            RemovePackageCommand = Track(new RelayCommand<PolicyPackageEditor>(
                package => CurrentPolicy?.RemovePackage(package),
                package => CurrentPolicy?.CanEdit == true && package != null));
            AddRevokedCommand = Track(new RelayCommand(
                () => CurrentPolicy?.AddRevokedVersion(),
                () => CurrentPolicy?.CanEdit == true));
            RemoveRevokedCommand = Track(new RelayCommand<RevokedVersionEditor>(
                revoked => CurrentPolicy?.RemoveRevokedVersion(revoked),
                revoked => CurrentPolicy?.CanEdit == true && revoked != null));
            AddDeviceOverrideCommand = Track(new RelayCommand(
                () => CurrentPolicy?.AddDeviceOverride(),
                () => CurrentPolicy?.CanEdit == true));
            RemoveDeviceOverrideCommand = Track(new RelayCommand<DeviceOverrideEditor>(
                device => CurrentPolicy?.RemoveDeviceOverride(device),
                device => CurrentPolicy?.CanEdit == true && device != null));
            AddDeviceOverrideFromSimulatorCommand = Track(new RelayCommand(
                () => CurrentPolicy?.AddDeviceOverrideFromSimulator(),
                () => CurrentPolicy?.CanEdit == true &&
                      !string.IsNullOrWhiteSpace(CurrentPolicy?.TestDeviceHash)));
        }

        internal GitHubApiClient Api { get; }
        internal GitHubAuthService Auth { get; }
        internal CredentialStore Credentials { get; }
        internal ReleaseManagerSettingsStore SettingsStore { get; }
        internal ReleaseManagerSettings Settings { get; private set; }
        internal bool IsDemoMode => _demoMode;

        public ObservableCollection<ReleaseRowViewModel> Releases { get; }
        public ICollectionView ReleasesView { get; }
        public ObservableCollection<WorkflowRunRowViewModel> WorkflowRuns { get; }
        public ObservableCollection<PolicyFileItemViewModel> PolicyFiles { get; }

        public RelayCommand AddStepCommand { get; }
        public RelayCommand<PolicyStepEditor> DuplicateStepCommand { get; }
        public RelayCommand<PolicyStepEditor> RemoveStepCommand { get; }
        public RelayCommand AddPackageCommand { get; }
        public RelayCommand<PolicyPackageEditor> RemovePackageCommand { get; }
        public RelayCommand AddRevokedCommand { get; }
        public RelayCommand<RevokedVersionEditor> RemoveRevokedCommand { get; }
        public RelayCommand AddDeviceOverrideCommand { get; }
        public RelayCommand<DeviceOverrideEditor> RemoveDeviceOverrideCommand { get; }
        public RelayCommand AddDeviceOverrideFromSimulatorCommand { get; }

        public string SelectedPage
        {
            get => _selectedPage;
            set
            {
                if (SetProperty(ref _selectedPage, value ?? "Releases"))
                {
                    OnPropertyChanged(nameof(IsReleasesPage));
                    OnPropertyChanged(nameof(IsPoliciesPage));
                    OnPropertyChanged(nameof(IsWorkflowsPage));
                    OnPropertyChanged(nameof(IsAnnouncementsPage));
                    OnPropertyChanged(nameof(IsTelemetryPage));
                }
            }
        }

        public bool IsReleasesPage => SelectedPage == "Releases";
        public bool IsPoliciesPage => SelectedPage == "Policies";
        public bool IsWorkflowsPage => SelectedPage == "Workflows";
        public bool IsAnnouncementsPage => SelectedPage == "Announcements";
        public bool IsTelemetryPage => SelectedPage == "Telemetry";

        public GitHubUser CurrentUser
        {
            get => _currentUser;
            private set
            {
                if (SetProperty(ref _currentUser, value))
                {
                    OnPropertyChanged(nameof(IsAuthenticated));
                    OnPropertyChanged(nameof(AccountTitle));
                    OnPropertyChanged(nameof(AccountSubtitle));
                    OnPropertyChanged(nameof(AccountInitials));
                }
            }
        }

        public bool IsAuthenticated => CurrentUser != null;
        public string AccountTitle => CurrentUser == null
            ? Loc.Get("Account_NotLoggedIn")
            : string.IsNullOrWhiteSpace(CurrentUser.Name)
                ? CurrentUser.Login
                : CurrentUser.Name;
        public string AccountSubtitle => CurrentUser == null
            ? Loc.Get("Account_LoginHint")
            : "@" + CurrentUser.Login;
        public string AccountInitials
        {
            get
            {
                if (CurrentUser == null)
                    return "GH";
                string source = string.IsNullOrWhiteSpace(CurrentUser.Name)
                    ? CurrentUser.Login
                    : CurrentUser.Name;
                source = new string(source.Where(char.IsLetterOrDigit).ToArray());
                if (string.IsNullOrWhiteSpace(source))
                    return "GH";
                return source.Length >= 2
                    ? source.Substring(0, 2).ToUpperInvariant()
                    : source.ToUpperInvariant();
            }
        }

        public string SourceRepository => Settings.SourceRepository;
        public string ReleaseRepository => Settings.ReleaseRepository;
        public string PolicyBranch => Settings.PolicyBranch;
        public string PolicyBranchLabel => ReleaseRepository + " · " + PolicyBranch;
        public string SourceRepositoryUrl => "https://github.com/" + SourceRepository;
        public string ReleaseRepositoryUrl => "https://github.com/" + ReleaseRepository;
        public string ActionsUrl =>
            "https://github.com/" + SourceRepository + "/actions/workflows/" + Settings.WorkflowFile;

        public ReleaseRowViewModel SelectedRelease
        {
            get => _selectedRelease;
            set => SetProperty(ref _selectedRelease, value);
        }

        public PolicyFileItemViewModel SelectedPolicyFile
        {
            get => _selectedPolicyFile;
            set
            {
                if (ReferenceEquals(_selectedPolicyFile, value))
                    return;
                SelectPolicyFile(value);
            }
        }

        public PolicyEditorViewModel CurrentPolicy => SelectedPolicyFile?.Editor;

        public string SearchText
        {
            get => _searchText;
            set
            {
                if (SetProperty(ref _searchText, value ?? string.Empty))
                    ReleasesView.Refresh();
            }
        }

        public string ReleaseFilterKey
        {
            get => _releaseFilterKey;
            set
            {
                if (SetProperty(ref _releaseFilterKey, value ?? "all"))
                    ReleasesView.Refresh();
            }
        }

        public bool IsBusy
        {
            get => _isBusy;
            private set => SetProperty(ref _isBusy, value);
        }

        public string BusyText
        {
            get => _busyText;
            private set => SetProperty(ref _busyText, value ?? string.Empty);
        }

        public string BannerMessage
        {
            get => _bannerMessage;
            private set => SetProperty(ref _bannerMessage, value ?? string.Empty);
        }

        public string BannerTone
        {
            get => _bannerTone;
            private set => SetProperty(ref _bannerTone, value ?? "info");
        }

        public bool HasBanner
        {
            get => _hasBanner;
            private set => SetProperty(ref _hasBanner, value);
        }

        public string ReleaseSummaryText
        {
            get => _releaseSummaryText;
            private set => SetProperty(ref _releaseSummaryText, value ?? string.Empty);
        }

        public string WorkflowSummaryText
        {
            get => _workflowSummaryText;
            private set => SetProperty(ref _workflowSummaryText, value ?? string.Empty);
        }

        public string PolicySummaryText
        {
            get => _policySummaryText;
            private set => SetProperty(ref _policySummaryText, value ?? string.Empty);
        }

        internal async Task InitializeAsync()
        {
            if (_demoMode)
            {
                LoadDemo();
                SetBanner(Loc.Get("Banner_DemoMode"), "info");
                return;
            }

            if (Settings.RememberToken && Credentials.TryReadToken(out string token))
            {
                try
                {
                    GitHubUser user = await Api.ValidateTokenAsync(token);
                    Api.SetToken(token);
                    CurrentUser = user;
                }
                catch
                {
                    Credentials.DeleteToken();
                    Api.SetToken(null);
                }
            }
            await RefreshAsync(reloadPolicies: true, discardPolicyEdits: true);
            await InitializeDeveloperDataAsync();
        }

        internal async Task RefreshAsync(bool reloadPolicies, bool discardPolicyEdits)
        {
            if (IsBusy)
                return;
            if (_demoMode)
            {
                LoadDemo();
                SetBanner(Loc.Get("Banner_DemoRefreshed"), "info");
                return;
            }
            if (!discardPolicyEdits &&
                PolicyFiles.Any(item => item.Editor?.IsDirty == true))
            {
                SetBanner(Loc.Get("Banner_UnsavedKept"), "warning");
                reloadPolicies = false;
            }

            BeginBusy(Loc.Get("Busy_Refresh"));
            try
            {
                var errors = new List<string>();
                Task<LoadResult<List<GitHubRelease>>> releasesTask = CaptureAsync(
                    () => Api.GetReleasesAsync(Settings.ReleaseRepository, 100));
                Task<LoadResult<GitHubWorkflowRunsResponse>> runsTask = CaptureAsync(
                    () => Api.GetWorkflowRunsAsync(Settings.SourceRepository, Settings.WorkflowFile, 40));
                Task<LoadResult<List<PolicyFileSnapshot>>> policyTask = null;
                if (reloadPolicies)
                {
                    policyTask = CaptureAsync(LoadPolicySnapshotsAsync);
                }
                await Task.WhenAll(
                    (Task)releasesTask,
                    (Task)runsTask,
                    (Task)policyTask ?? Task.CompletedTask);

                LoadResult<List<GitHubRelease>> releasesResult = await releasesTask;
                LoadResult<GitHubWorkflowRunsResponse> runsResult = await runsTask;
                LoadResult<List<PolicyFileSnapshot>> policyResult =
                    policyTask == null ? null : await policyTask;

                if (releasesResult.Success)
                    ApplyReleases(releasesResult.Value ?? new List<GitHubRelease>());
                else
                    errors.Add(releasesResult.Error);

                if (runsResult.Success)
                    ApplyWorkflowRuns(runsResult.Value?.WorkflowRuns ?? new List<GitHubWorkflowRun>());
                else
                    errors.Add(runsResult.Error);

                if (policyResult != null)
                {
                    if (policyResult.Success)
                        ApplyPolicies(policyResult.Value ?? new List<PolicyFileSnapshot>());
                    else
                        errors.Add(policyResult.Error);
                }

                if (errors.Count == 0)
                {
                    SetBanner(
                        Loc.Format(
                            "Banner_RefreshComplete",
                            Releases.Count,
                            WorkflowRuns.Count,
                            PolicyFiles.Count),
                        "success");
                }
                else
                {
                    SetBanner(
                        Loc.Format("Banner_RefreshPartial", string.Join(" · ", errors.Distinct())),
                        "warning");
                }
            }
            finally
            {
                EndBusy();
            }
        }

        internal async Task ApplyLoginAsync(
            GitHubUser user,
            string token,
            bool rememberLogin)
        {
            Api.SetToken(token);
            Settings.RememberToken = rememberLogin;
            if (rememberLogin)
                Credentials.WriteToken(token);
            else
                Credentials.DeleteToken();
            SaveSettings();
            CurrentUser = user;
            SetBanner(
                Loc.Format("Banner_LoggedIn", string.IsNullOrWhiteSpace(user.Name) ? user.Login : user.Name),
                "success");
            await RefreshAsync(reloadPolicies: false, discardPolicyEdits: false);
        }

        internal async Task LogoutAsync()
        {
            Api.SetToken(null);
            Credentials.DeleteToken();
            CurrentUser = null;
            SetBanner(Loc.Get("Banner_LoggedOut"), "info");
            await RefreshAsync(reloadPolicies: false, discardPolicyEdits: false);
        }

        internal void ApplySettings(ReleaseManagerSettings settings)
        {
            ReleaseManagerSettingsStore.Normalize(settings);
            Settings = settings;
            _launchService = new ReleaseLaunchService(Api, Settings);
            OnDeveloperPlatformSettingsChanged();
            SaveSettings();
            OnPropertyChanged(nameof(SourceRepository));
            OnPropertyChanged(nameof(ReleaseRepository));
            OnPropertyChanged(nameof(PolicyBranch));
            OnPropertyChanged(nameof(PolicyBranchLabel));
            OnPropertyChanged(nameof(SourceRepositoryUrl));
            OnPropertyChanged(nameof(ReleaseRepositoryUrl));
            OnPropertyChanged(nameof(ActionsUrl));
        }

        internal void PersistSettings()
        {
            SaveSettings();
        }

        internal async Task<ReleaseLaunchContext> BuildReleaseLaunchContextAsync()
        {
            if (IsBusy)
                return null;
            BeginBusy(Loc.Get("Busy_PrepareRelease"));
            try
            {
                return await _launchService.BuildContextAsync();
            }
            catch (Exception ex)
            {
                SetBanner(Loc.Format("Banner_ActionFailed", ex.Message), "danger");
                return null;
            }
            finally
            {
                EndBusy();
            }
        }

        internal async Task<bool> ExecuteReleaseRequestAsync(
            ReleaseLaunchRequest request,
            ReleaseLaunchContext context)
        {
            if (IsBusy)
                return false;
            BeginBusy(Loc.Get("Busy_Release"));
            ReleaseActionResult result;
            try
            {
                result = await _launchService.ExecuteAsync(request, context);
            }
            catch (Exception ex)
            {
                SetBanner(Loc.Format("Banner_ActionFailed", ex.Message), "danger");
                return false;
            }
            finally
            {
                EndBusy();
            }

            await RefreshAsync(reloadPolicies: false, discardPolicyEdits: false);
            SetBanner(result.Summary + " " + result.Url, "success");
            return true;
        }

        internal async Task<bool> CommitCurrentPolicyAsync(string commitMessage)
        {
            PolicyEditorViewModel editor = CurrentPolicy;
            if (editor == null)
                return false;
            if (!editor.CanEdit)
            {
                SetBanner(Loc.Get("Banner_PolicyReadOnly"), "warning");
                return false;
            }
            if (!editor.TryBuildCommitJson(out string json, out string error))
            {
                SetBanner(Loc.Format("Banner_PolicyInvalid", error), "danger");
                return false;
            }
            if (IsBusy)
                return false;

            BeginBusy(Loc.Get("Busy_CommitPolicy"));
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(json);
                GitHubContentUpdateResult result = await Api.PutFileAsync(
                    Settings.ReleaseRepository,
                    editor.FilePath,
                    Settings.PolicyBranch,
                    Convert.ToBase64String(bytes),
                    commitMessage,
                    editor.RemoteSha);
                string newSha = result?.Content?.Sha ?? editor.RemoteSha;
                editor.MarkCommitted(newSha, json);
                UpdateReleasePolicyReferences();
                string commitSha = result?.Commit?.Sha ?? string.Empty;
                SetBanner(
                    Loc.Format(
                        "Banner_PolicyCommitted",
                        editor.FilePath,
                        commitSha.Length > 7 ? commitSha.Substring(0, 7) : commitSha),
                    "success");
                return true;
            }
            catch (Exception ex)
            {
                SetBanner(Loc.Format("Banner_ActionFailed", ex.Message), "danger");
                return false;
            }
            finally
            {
                EndBusy();
            }
        }

        internal async Task<bool> VerifySelectedReleaseAsync()
        {
            ReleaseRowViewModel release = SelectedRelease;
            if (release == null)
                return false;
            ReleaseAssetRowViewModel manifest = release.ManifestAsset;
            if (manifest == null)
            {
                SetBanner(Loc.Format("Banner_VerifyNoManifest", release.TagName), "warning");
                return false;
            }

            BeginBusy(Loc.Get("Busy_VerifyRelease"));
            try
            {
                string actualSha = ExtractSha256Digest(manifest.Digest);
                if (string.IsNullOrWhiteSpace(actualSha))
                {
                    byte[] data = await Api.DownloadBytesAsync(manifest.DownloadUrl);
                    actualSha = Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();
                }

                List<ReleasePolicyReference> references = CollectPolicyReferences(release.TagName);
                if (references.Count == 0)
                {
                    SetBanner(
                        Loc.Format(
                            "Banner_VerifyNotReferenced",
                            release.TagName,
                            actualSha.Substring(0, Math.Min(12, actualSha.Length))),
                        "warning");
                    return false;
                }

                List<ReleasePolicyReference> mismatches = references
                    .Where(reference => !string.Equals(
                        reference.ManifestSha256,
                        actualSha,
                        StringComparison.OrdinalIgnoreCase))
                    .ToList();
                if (mismatches.Count > 0)
                {
                    SetBanner(
                        Loc.Format(
                            "Banner_VerifyMismatch",
                            release.TagName,
                            string.Join(", ", mismatches.Select(r => r.PolicyPath))),
                        "danger");
                    return false;
                }

                SetBanner(
                    Loc.Format(
                        "Banner_VerifySuccess",
                        release.TagName,
                        string.Join(", ", references.Select(r => r.PolicyPath)),
                        actualSha.Substring(0, Math.Min(12, actualSha.Length))),
                    "success");
                return true;
            }
            catch (Exception ex)
            {
                SetBanner(Loc.Format("Banner_ActionFailed", ex.Message), "danger");
                return false;
            }
            finally
            {
                EndBusy();
            }
        }

        internal void ApplyPackageImport(PackageImportSelection selection)
        {
            CurrentPolicy?.ApplyPackageImport(selection);
            SetBanner(
                Loc.Format("Banner_PackageImported", selection.Version),
                "info");
        }

        internal void SetBanner(string message, string tone)
        {
            BannerMessage = message;
            BannerTone = tone;
            HasBanner = !string.IsNullOrWhiteSpace(message);
        }

        internal void ClearBanner()
        {
            HasBanner = false;
        }

        internal void SelectPage(string page)
        {
            SelectedPage = page;
        }

        private void LoadDemo()
        {
            DemoDataState state = DemoData.Create();
            ApplyReleases(state.Releases);
            ApplyWorkflowRuns(state.WorkflowRuns);
            ApplyPolicies(state.PolicySnapshots);
            ApplyDeveloperDemoData(state);
        }

        private void ApplyReleases(IReadOnlyList<GitHubRelease> releases)
        {
            string previouslySelectedTag = SelectedRelease?.TagName;
            SelectedRelease = null;
            Releases.Clear();
            foreach (GitHubRelease release in releases)
                Releases.Add(new ReleaseRowViewModel(release));
            SelectedRelease = Releases.FirstOrDefault(item =>
                                  string.Equals(
                                      item.TagName,
                                      previouslySelectedTag,
                                      StringComparison.OrdinalIgnoreCase)) ??
                              Releases.FirstOrDefault();

            var comparer = Comparer<string>.Create(ReleaseVersionHelper.CompareReleaseTags);
            ReleaseRowViewModel latestStable = Releases
                .Where(release => release.IsStable)
                .OrderByDescending(release => release.TagName, comparer)
                .FirstOrDefault();
            ReleaseRowViewModel latestPrerelease = Releases
                .Where(release => !release.Draft &&
                                  !release.IsAlias &&
                                  (release.Channel == "preview" || release.Channel == "beta"))
                .OrderByDescending(release => release.TagName, comparer)
                .FirstOrDefault();
            ReleaseSummaryText = Loc.Format(
                "Release_Summary",
                Releases.Count(item => !item.Draft),
                latestStable?.Version ?? "—",
                latestPrerelease?.Version ?? "—");
            ReleasesView.Refresh();
            UpdateReleasePolicyReferences();
        }

        private void ApplyWorkflowRuns(IReadOnlyList<GitHubWorkflowRun> runs)
        {
            WorkflowRuns.Clear();
            foreach (GitHubWorkflowRun run in runs)
                WorkflowRuns.Add(new WorkflowRunRowViewModel(run));

            int running = WorkflowRuns.Count(run =>
                run.Status != "completed");
            WorkflowSummaryText = running > 0
                ? Loc.Format("Workflow_SummaryRunning", running, WorkflowRuns.Count)
                : Loc.Format("Workflow_SummaryIdle", WorkflowRuns.Count);
        }

        private void ApplyPolicies(IReadOnlyList<PolicyFileSnapshot> snapshots)
        {
            string previouslySelectedPath =
                SelectedPolicyFile?.Descriptor.Path ?? Settings.LastPolicyPath;
            foreach (PolicyFileItemViewModel item in PolicyFiles)
            {
                if (item.Editor != null)
                    item.Editor.DocumentChanged -= Editor_DocumentChanged;
            }
            PolicyFiles.Clear();

            foreach (PolicyFileDescriptor descriptor in PolicyFileDescriptor.KnownFiles)
            {
                PolicyFileSnapshot snapshot = snapshots.FirstOrDefault(candidate =>
                    string.Equals(
                        candidate.Descriptor.Path,
                        descriptor.Path,
                        StringComparison.OrdinalIgnoreCase));
                var editor = new PolicyEditorViewModel(descriptor, snapshot);
                editor.DocumentChanged += Editor_DocumentChanged;
                PolicyFiles.Add(new PolicyFileItemViewModel(descriptor, editor));
            }

            PolicyFileItemViewModel selected = PolicyFiles.FirstOrDefault(item =>
                string.Equals(
                    item.Descriptor.Path,
                    previouslySelectedPath,
                    StringComparison.OrdinalIgnoreCase));
            SelectPolicyFile(selected ?? PolicyFiles.FirstOrDefault());
            int loaded = PolicyFiles.Count(item => item.Exists);
            int active = PolicyFiles.Count(item => item.Descriptor.IsSupported);
            PolicySummaryText = Loc.Format("Policy_Summary", loaded, active);
            UpdateReleasePolicyReferences();
        }

        private async Task<List<PolicyFileSnapshot>> LoadPolicySnapshotsAsync()
        {
            Task<PolicyFileSnapshot>[] tasks = PolicyFileDescriptor.KnownFiles
                .Select(async descriptor =>
                {
                    var file = await Api.GetFileAsync(
                        Settings.ReleaseRepository,
                        descriptor.Path,
                        Settings.PolicyBranch);
                    if (file == null || string.IsNullOrWhiteSpace(file.Content))
                        return null;
                    byte[] bytes = Convert.FromBase64String(file.Content);
                    string json = Encoding.UTF8.GetString(bytes).TrimStart('\uFEFF');
                    return new PolicyFileSnapshot
                    {
                        Descriptor = descriptor,
                        Sha = file.Sha,
                        Json = json,
                        LoadedAt = DateTimeOffset.Now
                    };
                })
                .ToArray();
            PolicyFileSnapshot[] results = await Task.WhenAll(tasks);
            return results.Where(snapshot => snapshot != null).ToList();
        }

        private void SelectPolicyFile(PolicyFileItemViewModel item)
        {
            if (ReferenceEquals(_selectedPolicyFile, item))
                return;
            if (_selectedPolicyFile != null)
                _selectedPolicyFile.IsSelected = false;
            _selectedPolicyFile = item;
            if (_selectedPolicyFile != null)
                _selectedPolicyFile.IsSelected = true;
            OnPropertyChanged(nameof(SelectedPolicyFile));
            OnPropertyChanged(nameof(CurrentPolicy));
            RaisePolicyCommandStates();
            if (_selectedPolicyFile != null)
            {
                Settings.LastPolicyPath = _selectedPolicyFile.Descriptor.Path;
                SaveSettings();
            }
        }

        private bool FilterRelease(object candidate)
        {
            if (!(candidate is ReleaseRowViewModel release))
                return false;
            if (!string.IsNullOrWhiteSpace(SearchText))
            {
                string query = SearchText.Trim();
                bool matches = release.TagName.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                               release.Title.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0 ||
                               release.Body.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0;
                if (!matches)
                    return false;
            }

            return ReleaseFilterKey switch
            {
                "stable" => release.Channel == "stable" && !release.IsAlias && !release.Draft,
                "prerelease" => (release.Channel == "preview" || release.Channel == "beta") &&
                                !release.IsAlias &&
                                !release.Draft,
                "draft" => release.Draft,
                "alias" => release.IsAlias,
                _ => true
            };
        }

        private List<ReleasePolicyReference> CollectPolicyReferences(string releaseTag)
        {
            var references = new List<ReleasePolicyReference>();
            foreach (PolicyFileItemViewModel item in PolicyFiles)
            {
                UpdatePolicyDocument document = item.Editor?.BuiltDocument;
                if (document?.Packages == null)
                    continue;
                foreach (KeyValuePair<string, UpdatePolicyPackage> package in document.Packages)
                {
                    if (package.Value == null ||
                        !string.Equals(
                            package.Value.ReleaseTag,
                            releaseTag,
                            StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    references.Add(new ReleasePolicyReference
                    {
                        PolicyPath = item.Descriptor.Path,
                        Channel = item.Descriptor.Channel,
                        Track = item.Descriptor.Track,
                        PackageVersion = package.Key,
                        ReleaseTag = package.Value.ReleaseTag,
                        Manifest = package.Value.Manifest,
                        ManifestSha256 = package.Value.ManifestSha256
                    });
                }
            }
            return references;
        }

        private void UpdateReleasePolicyReferences()
        {
            foreach (ReleaseRowViewModel release in Releases)
            {
                List<ReleasePolicyReference> references = CollectPolicyReferences(release.TagName);
                if (references.Count == 0)
                {
                    release.SetPolicyReferences(Loc.Get("Release_NoPolicyReference"), "neutral");
                }
                else
                {
                    string summary = string.Join(
                        " · ",
                        references.Select(reference =>
                            reference.PolicyPath + " → " + reference.PackageVersion));
                    release.SetPolicyReferences(
                        Loc.Format("Release_PolicyReferences", summary),
                        "accent");
                }
            }
        }

        private void Editor_DocumentChanged(object sender, EventArgs e)
        {
            UpdateReleasePolicyReferences();
            if (ReferenceEquals(sender, CurrentPolicy))
                RaisePolicyCommandStates();
        }

        private void RaisePolicyCommandStates()
        {
            foreach (AsyncRelayCommand command in _policyCommands)
                command.RaiseCanExecuteChanged();
            foreach (RelayCommand command in _plainPolicyCommands)
                command.RaiseCanExecuteChanged();
            AddStepCommand?.RaiseCanExecuteChanged();
            DuplicateStepCommand?.RaiseCanExecuteChanged();
            RemoveStepCommand?.RaiseCanExecuteChanged();
            AddPackageCommand?.RaiseCanExecuteChanged();
            RemovePackageCommand?.RaiseCanExecuteChanged();
            AddRevokedCommand?.RaiseCanExecuteChanged();
            RemoveRevokedCommand?.RaiseCanExecuteChanged();
            AddDeviceOverrideCommand?.RaiseCanExecuteChanged();
            RemoveDeviceOverrideCommand?.RaiseCanExecuteChanged();
            AddDeviceOverrideFromSimulatorCommand?.RaiseCanExecuteChanged();
        }

        private T Track<T>(T command) where T : class
        {
            if (command is AsyncRelayCommand asyncCommand)
                _policyCommands.Add(asyncCommand);
            else if (command is RelayCommand plainCommand)
                _plainPolicyCommands.Add(plainCommand);
            return command;
        }

        private async Task<LoadResult<T>> CaptureAsync<T>(Func<Task<T>> action)
        {
            try
            {
                return new LoadResult<T>
                {
                    Success = true,
                    Value = await action()
                };
            }
            catch (Exception ex)
            {
                return new LoadResult<T>
                {
                    Success = false,
                    Error = ex.Message
                };
            }
        }

        private void BeginBusy(string text)
        {
            BusyText = text;
            IsBusy = true;
        }

        private void EndBusy()
        {
            IsBusy = false;
            BusyText = string.Empty;
        }

        private void SaveSettings()
        {
            try
            {
                SettingsStore.Save(Settings);
            }
            catch
            {
                // Settings persistence is best-effort and must not block release operations.
            }
        }

        private static string ExtractSha256Digest(string digest)
        {
            if (string.IsNullOrWhiteSpace(digest))
                return null;
            string value = digest.Trim();
            const string prefix = "sha256:";
            if (!value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                return null;
            string hash = value.Substring(prefix.Length);
            return hash.Length == 64 ? hash.ToLowerInvariant() : null;
        }

        private sealed class LoadResult<T>
        {
            public bool Success { get; set; }
            public T Value { get; set; }
            public string Error { get; set; }
        }

    }
}
