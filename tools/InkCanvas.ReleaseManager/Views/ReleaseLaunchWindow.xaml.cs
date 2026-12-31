using System;
using System.Windows;
using System.Windows.Controls;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;
using InkCanvas.ReleaseManager.Services;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class ReleaseLaunchWindow : Window
    {
        private readonly ReleaseLaunchContext _context;
        private bool _initialized;
        private string _suggestedVersion = string.Empty;

        internal ReleaseLaunchWindow(ReleaseLaunchContext context)
        {
            InitializeComponent();
            _context = context ?? new ReleaseLaunchContext();
            _initialized = true;
            RouteCombo.SelectedIndex = 0;
            UpdateRouteUi();
        }

        internal ReleaseLaunchRequest Request { get; private set; }

        private void RouteCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_initialized)
                UpdateRouteUi();
        }

        private void SuggestionButton_Click(object sender, RoutedEventArgs e)
        {
            if (!string.IsNullOrWhiteSpace(_suggestedVersion))
                VersionBox.Text = _suggestedVersion;
        }

        private void ContinueButton_Click(object sender, RoutedEventArgs e)
        {
            ReleaseRoute route = GetSelectedRoute();
            var request = new ReleaseLaunchRequest
            {
                Route = route,
                Version = (VersionBox.Text ?? string.Empty).Trim(),
                RefSha = ReleaseLaunchService.UsesTagRoute(route)
                    ? (RefShaBox.Text ?? string.Empty).Trim()
                    : string.Empty,
                Draft = DraftCheck.Visibility == Visibility.Visible && DraftCheck.IsChecked == true,
                Severity = GetSelectedTag(SeverityCombo) ?? "optional"
            };
            string error = ReleaseLaunchService.ValidateRequest(request, _context);
            if (!string.IsNullOrWhiteSpace(error))
            {
                ErrorText.Text = error;
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            Request = request;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void UpdateRouteUi()
        {
            ReleaseRoute route = GetSelectedRoute();
            _suggestedVersion = route switch
            {
                ReleaseRoute.PreviewTag => _context.SuggestedPreviewVersion,
                ReleaseRoute.BetaTag => _context.SuggestedBetaVersion,
                _ => _context.SuggestedStableVersion
            } ?? string.Empty;

            VersionBox.Text = _suggestedVersion;
            SuggestionButton.Content = string.IsNullOrWhiteSpace(_suggestedVersion)
                ? Loc.Get("ReleaseLaunch_NoSuggestion")
                : Loc.Format("ReleaseLaunch_UseSuggestion", _suggestedVersion);
            SuggestionButton.IsEnabled = !string.IsNullOrWhiteSpace(_suggestedVersion);
            RouteSummaryText.Text = Loc.Get("ReleaseLaunch_Summary_" + route);

            bool tagRoute = ReleaseLaunchService.UsesTagRoute(route);
            RefPanel.Visibility = tagRoute ? Visibility.Visible : Visibility.Collapsed;
            GitHubBranch branch = _context.Net10Branch;
            if (tagRoute)
            {
                RefShaBox.Text = branch?.Commit?.Sha ?? string.Empty;
                string message = branch?.Commit?.Commit?.Message ?? string.Empty;
                int newline = message.IndexOfAny(new[] { '\r', '\n' });
                if (newline >= 0)
                    message = message.Substring(0, newline);
                CommitInfoText.Text = string.IsNullOrWhiteSpace(message)
                    ? Loc.Get("ReleaseLaunch_BranchMissing")
                    : Loc.Format("ReleaseLaunch_BranchHead", branch.Name, message);
            }

            SeverityPanel.Visibility = route == ReleaseRoute.StableNet10
                ? Visibility.Visible
                : Visibility.Collapsed;
            bool showDraft = route == ReleaseRoute.StableNet10 || route == ReleaseRoute.StableNet6;
            DraftCheck.Visibility = showDraft ? Visibility.Visible : Visibility.Collapsed;
            DraftCheck.IsChecked = false;

            FixedPanel.Visibility = tagRoute ? Visibility.Collapsed : Visibility.Visible;
            if (!tagRoute)
            {
                string branchName = route == ReleaseRoute.StableNet10 ? "net10" : "net6";
                FixedActionText.Text = Loc.Format(
                    route == ReleaseRoute.JointStableDraft
                        ? "ReleaseLaunch_WorkflowJointDraft"
                        : "ReleaseLaunch_WorkflowDispatch",
                    branchName);
            }
            ErrorText.Visibility = Visibility.Collapsed;
        }

        private ReleaseRoute GetSelectedRoute()
        {
            if (RouteCombo.SelectedItem is ComboBoxItem item &&
                item.Tag is string tag &&
                Enum.TryParse(tag, out ReleaseRoute route))
            {
                return route;
            }
            return ReleaseRoute.PreviewTag;
        }

        private static string GetSelectedTag(ComboBox comboBox)
        {
            return (comboBox.SelectedItem as ComboBoxItem)?.Tag as string;
        }
    }
}
