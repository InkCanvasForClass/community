using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;
using InkCanvas.ReleaseManager.ViewModels;
using InkCanvas.ReleaseManager.Views;

namespace InkCanvas.ReleaseManager
{
    public partial class MainWindow : Window
    {
        private readonly MainViewModel _viewModel;
        private bool _initialized;
        private bool _allowClose;

        internal MainWindow(MainViewModel viewModel)
        {
            InitializeComponent();
            _viewModel = viewModel;
            DataContext = _viewModel;
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            Loaded += MainWindow_Loaded;
            Closing += MainWindow_Closing;
            Closed += (_, _) => _viewModel.PersistSettings();
        }

        private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_initialized)
                return;
            _initialized = true;
            await _viewModel.InitializeAsync();
            RenderReleaseNotes();
            RenderAnnouncementContent();
        }

        private void ViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedRelease))
                RenderReleaseNotes();
            else if (e.PropertyName == nameof(MainViewModel.SelectedAnnouncement))
                RenderAnnouncementContent();
        }

        private void RenderReleaseNotes()
        {
            ReleaseNotesViewer.Document = ReleaseNotesRenderer.Render(
                _viewModel.SelectedRelease?.Body ?? string.Empty);
        }

        private void RenderAnnouncementContent()
        {
            AnnouncementContentViewer.Document = ReleaseNotesRenderer.Render(
                _viewModel.SelectedAnnouncement?.Content ?? string.Empty);
        }

        private void NavReleases_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.SelectPage("Releases");
        }

        private void NavPolicies_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.SelectPage("Policies");
        }

        private void NavWorkflows_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.SelectPage("Workflows");
        }

        private void NavAnnouncements_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.SelectPage("Announcements");
        }

        private void NavTelemetry_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.SelectPage("Telemetry");
        }

        private void ClearBannerButton_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.ClearBanner();
        }

        private async void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            bool hasUnsaved = _viewModel.PolicyFiles.Any(item => item.Editor?.IsDirty == true);
            if (hasUnsaved && !Confirm(
                    Loc.Get("Confirm_DiscardRefreshTitle"),
                    Loc.Get("Confirm_DiscardRefreshMessage"),
                    Loc.Get("Confirm_DiscardAction"),
                    danger: true))
            {
                return;
            }
            await _viewModel.RefreshAsync(reloadPolicies: true, discardPolicyEdits: true);
        }

        private async void LoginButton_Click(object sender, RoutedEventArgs e)
        {
            await EnsureAuthenticatedAsync();
        }

        private async void LogoutButton_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm(
                    Loc.Get("Confirm_LogoutTitle"),
                    Loc.Get("Confirm_LogoutMessage"),
                    Loc.Get("Account_Logout"),
                    danger: false))
            {
                return;
            }
            await _viewModel.LogoutAsync();
        }

        private async void SettingsButton_Click(object sender, RoutedEventArgs e)
        {
            var window = new SettingsWindow(_viewModel.Settings) { Owner = this };
            if (window.ShowDialog() != true)
                return;
            _viewModel.ApplySettings(window.UpdatedSettings);
            await _viewModel.RefreshAsync(reloadPolicies: true, discardPolicyEdits: true);
            await _viewModel.RefreshAnnouncementsAsync(false);
            await _viewModel.RefreshDeveloperTelemetryAsync(false);
        }

        private async void RefreshAnnouncementsButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.RefreshAnnouncementsAsync(true);
        }

        private async void RefreshTelemetryButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.RefreshDeveloperTelemetryAsync(true);
        }

        private void TelemetryDetailButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is TelemetryDataRowViewModel row)
            {
                new TelemetryDetailWindow(row)
                {
                    Owner = this
                }.ShowDialog();
            }
        }

        private async void TelemetryIssueDetailButton_Click(object sender, RoutedEventArgs e)
        {
            if ((sender as FrameworkElement)?.DataContext is not TelemetryIssueRowViewModel issue)
                return;

            string content = issue.FullDetailsText;
            if (_viewModel.IsDemoMode)
            {
                content = BuildIssueDetailContent(
                    issue,
                    Array.Empty<DeveloperTelemetryDataRow>());
            }
            else
            {
                try
                {
                    System.Collections.Generic.List<DeveloperTelemetryDataRow> logs =
                        await _viewModel.DeveloperClient.GetTelemetryIssueLogsAsync(issue.Id);
                    content = BuildIssueDetailContent(issue, logs);
                }
                catch (Exception ex)
                {
                    content += Environment.NewLine + Environment.NewLine +
                               Loc.Format("Telemetry_IssueLogsLoadFailed", ex.Message);
                }
            }

            string meta = issue.Title;
            if (!string.IsNullOrWhiteSpace(issue.Fingerprint))
            {
                meta += Environment.NewLine +
                        Loc.Format("Telemetry_IssueFingerprint", issue.Fingerprint);
            }
            meta += Environment.NewLine + Loc.Format(
                "Telemetry_IssueDetailMeta",
                issue.Id,
                issue.CountText,
                issue.AffectedText,
                issue.LastSeenDisplay);

            new TelemetryDetailWindow(
                Loc.Get("Telemetry_IssueDetailTitle"),
                meta,
                content)
            {
                Owner = this
            }.ShowDialog();
        }

        private static string BuildIssueDetailContent(
            TelemetryIssueRowViewModel issue,
            System.Collections.Generic.IReadOnlyList<DeveloperTelemetryDataRow> logs)
        {
            var sections = new System.Collections.Generic.List<string>();
            if (!string.IsNullOrWhiteSpace(issue.SampleContentText))
            {
                sections.Add(
                    Loc.Get("Telemetry_IssueSampleContent") +
                    Environment.NewLine +
                    issue.SampleContentText);
            }

            if (logs != null && logs.Count > 0)
            {
                var builder = new StringBuilder();
                builder.Append(Loc.Format("Telemetry_IssueRelatedLogs", logs.Count));
                for (int index = 0; index < logs.Count; index++)
                {
                    DeveloperTelemetryDataRow log = logs[index];
                    string summary = string.Join(
                        " · ",
                        new[]
                        {
                            log.DataType,
                            log.Version,
                            log.Environment,
                            log.OperatingSystem,
                            log.DeviceId,
                            log.Timestamp?.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss")
                        }.Where(value => !string.IsNullOrWhiteSpace(value)));
                    builder.AppendLine();
                    builder.AppendLine();
                    builder.AppendLine(Loc.Format(
                        "Telemetry_IssueLogHeader",
                        index + 1,
                        summary));
                    builder.Append(TelemetryDataRowViewModel.FormatDetailContent(log.Content));
                }
                sections.Add(builder.ToString().TrimEnd());
            }
            else if (sections.Count > 0)
            {
                sections.Add(Loc.Get("Telemetry_IssueNoLogs"));
            }

            return sections.Count == 0
                ? issue.Title
                : string.Join(Environment.NewLine + Environment.NewLine, sections);
        }

        private void LoadMoreRecentTelemetryButton_Click(object sender, RoutedEventArgs e)
        {
            _viewModel.LoadMoreRecentTelemetry();
        }

        private async void LoadOlderRecentTelemetryButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.LoadOlderRecentTelemetryAsync();
        }

        private void OpenDeveloperAnnouncementsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(_viewModel.DeveloperAnnouncementsUrl);
        }

        private void OpenDeveloperTelemetryButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(_viewModel.DeveloperTelemetryUrl);
        }

        private async void ConnectDeveloperPlatformButton_Click(object sender, RoutedEventArgs e)
        {
            var window = new DeveloperPlatformLoginWindow(
                _viewModel.Settings.DeveloperPlatformBaseUrl)
            {
                Owner = this
            };
            if (window.ShowDialog() != true || window.Session == null)
                return;
            await _viewModel.ApplyDeveloperPlatformLoginAsync(window.Session, window.User);
        }

        private async void DisconnectDeveloperPlatformButton_Click(object sender, RoutedEventArgs e)
        {
            if (!Confirm(
                    Loc.Get("Confirm_DisconnectDeveloperTitle"),
                    Loc.Get("Confirm_DisconnectDeveloperMessage"),
                    Loc.Get("Telemetry_Disconnect"),
                    danger: false))
            {
                return;
            }
            await _viewModel.LogoutDeveloperPlatformAsync();
        }

        private async void LaunchReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            if (!await EnsureAuthenticatedAsync())
                return;
            ReleaseLaunchContext context = await _viewModel.BuildReleaseLaunchContextAsync();
            if (context == null)
                return;

            var window = new ReleaseLaunchWindow(context) { Owner = this };
            if (window.ShowDialog() != true || window.Request == null)
                return;

            ReleaseLaunchRequest request = window.Request;
            string summary = Loc.Get("ReleaseLaunch_Summary_" + request.Route);
            string detail = ReleaseLaunchService.UsesTagRoute(request.Route)
                ? Loc.Format(
                    "ReleaseConfirm_DetailTag",
                    request.Version,
                    request.RefSha,
                    _viewModel.SourceRepository)
                : Loc.Format(
                    "ReleaseConfirm_DetailWorkflow",
                    request.Version,
                    _viewModel.SourceRepository,
                    _viewModel.Settings.WorkflowFile,
                    request.Draft ? Loc.Get("Common_Yes") : Loc.Get("Common_No"));
            if (!Confirm(
                    Loc.Get("ReleaseConfirm_Title"),
                    summary + Environment.NewLine + Loc.Get("ReleaseConfirm_Warning"),
                    Loc.Get("ReleaseConfirm_Action"),
                    danger: true,
                    detail: detail))
            {
                return;
            }

            if (await _viewModel.ExecuteReleaseRequestAsync(request, context))
                _viewModel.SelectPage("Workflows");
        }

        private async void VerifyReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            await _viewModel.VerifySelectedReleaseAsync();
        }

        private void OpenReleaseRepoButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(_viewModel.ReleaseRepositoryUrl);
        }

        private void OpenActionsButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(_viewModel.ActionsUrl);
        }

        private void OpenSelectedReleaseButton_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(_viewModel.SelectedRelease?.HtmlUrl);
        }

        private void OpenUrlButton_Click(object sender, RoutedEventArgs e)
        {
            string url = (sender as FrameworkElement)?.Tag as string;
            OpenUrl(url);
        }

        private void ImportPackageButton_Click(object sender, RoutedEventArgs e)
        {
            PolicyEditorViewModel editor = _viewModel.CurrentPolicy;
            if (editor == null || !editor.CanEdit)
            {
                _viewModel.SetBanner(Loc.Get("Banner_PolicyReadOnly"), "warning");
                return;
            }

            var window = new PackageImportWindow(_viewModel.Api, _viewModel.Releases)
            {
                Owner = this
            };
            if (window.ShowDialog() != true || window.Selection == null)
                return;

            PackageImportSelection selection = window.Selection;
            PolicyPackageEditor existing = editor.Packages.FirstOrDefault(package =>
                string.Equals(
                    (package.Version ?? string.Empty).Trim(),
                    selection.Version,
                    StringComparison.OrdinalIgnoreCase));
            if (existing != null &&
                (!string.Equals(existing.ReleaseTag, selection.ReleaseTag, StringComparison.Ordinal) ||
                 !string.Equals(existing.Manifest, selection.Manifest, StringComparison.Ordinal) ||
                 !string.Equals(
                     existing.ManifestSha256,
                     selection.ManifestSha256,
                     StringComparison.OrdinalIgnoreCase)))
            {
                if (!Confirm(
                        Loc.Get("Confirm_OverwritePackageTitle"),
                        Loc.Format("Confirm_OverwritePackageMessage", selection.Version),
                        Loc.Get("Confirm_OverwriteAction"),
                        danger: true))
                {
                    return;
                }
            }
            _viewModel.ApplyPackageImport(selection);
        }

        private async void CommitPolicyButton_Click(object sender, RoutedEventArgs e)
        {
            PolicyEditorViewModel editor = _viewModel.CurrentPolicy;
            if (editor == null)
                return;
            if (!editor.CanEdit)
            {
                _viewModel.SetBanner(Loc.Get("Banner_PolicyReadOnly"), "warning");
                return;
            }
            if (!editor.IsValid)
            {
                _viewModel.SetBanner(
                    Loc.Format("Banner_PolicyInvalid", editor.ValidationError),
                    "danger");
                return;
            }
            if (!editor.IsDirty)
            {
                _viewModel.SetBanner(Loc.Get("Banner_PolicyNoChanges"), "info");
                return;
            }
            if (!await EnsureAuthenticatedAsync())
                return;

            long.TryParse(editor.RevisionText, out long revision);
            string suggestedMessage = "chore(policy): update " + editor.FilePath +
                                      " revision " + revision;
            var window = new CommitPolicyWindow(
                _viewModel.ReleaseRepository,
                _viewModel.PolicyBranch,
                editor.FilePath,
                revision,
                suggestedMessage)
            {
                Owner = this
            };
            if (window.ShowDialog() == true)
                await _viewModel.CommitCurrentPolicyAsync(window.CommitMessage);
        }

        private void DiscardPolicyButton_Click(object sender, RoutedEventArgs e)
        {
            PolicyEditorViewModel editor = _viewModel.CurrentPolicy;
            if (editor == null || !editor.IsDirty)
                return;
            if (!Confirm(
                    Loc.Get("Confirm_DiscardPolicyTitle"),
                    Loc.Format("Confirm_DiscardPolicyMessage", editor.FilePath),
                    Loc.Get("Confirm_DiscardAction"),
                    danger: true))
            {
                return;
            }
            editor.Reload();
            _viewModel.SetBanner(Loc.Get("Banner_PolicyDiscarded"), "info");
        }

        private void CopyJsonButton_Click(object sender, RoutedEventArgs e)
        {
            string json = _viewModel.CurrentPolicy?.JsonPreview;
            if (string.IsNullOrWhiteSpace(json))
                return;
            try
            {
                Clipboard.SetText(json);
                _viewModel.SetBanner(Loc.Get("Banner_JsonCopied"), "info");
            }
            catch (Exception ex)
            {
                _viewModel.SetBanner(Loc.Format("Banner_ActionFailed", ex.Message), "danger");
            }
        }

        private async Task<bool> EnsureAuthenticatedAsync()
        {
            if (_viewModel.IsAuthenticated)
                return true;
            var window = new LoginWindow(
                _viewModel.Api,
                _viewModel.Auth,
                _viewModel.Settings,
                _viewModel.SettingsStore,
                autoStartLogin: true)
            {
                Owner = this
            };
            if (window.ShowDialog() != true ||
                window.AuthenticatedUser == null ||
                string.IsNullOrWhiteSpace(window.AccessToken))
            {
                return false;
            }
            await _viewModel.ApplyLoginAsync(
                window.AuthenticatedUser,
                window.AccessToken,
                window.RememberLogin);
            return true;
        }

        private void MainWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_allowClose)
                return;
            bool hasUnsaved = _viewModel.PolicyFiles.Any(item => item.Editor?.IsDirty == true);
            if (!hasUnsaved)
                return;
            bool discard = Confirm(
                Loc.Get("Confirm_CloseTitle"),
                Loc.Get("Confirm_CloseMessage"),
                Loc.Get("Confirm_DiscardAction"),
                danger: true);
            if (!discard)
                e.Cancel = true;
            else
                _allowClose = true;
        }

        private bool Confirm(
            string title,
            string message,
            string confirmText,
            bool danger = false,
            string detail = null)
        {
            var window = new ConfirmWindow(title, message, confirmText, danger, detail)
            {
                Owner = this
            };
            return window.ShowDialog() == true;
        }

        private void OpenUrl(string url)
        {
            if (string.IsNullOrWhiteSpace(url) ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ||
                !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            {
                _viewModel.SetBanner(Loc.Get("Banner_OpenUrlFailed"), "warning");
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _viewModel.SetBanner(Loc.Format("Banner_ActionFailed", ex.Message), "danger");
            }
        }
    }
}
