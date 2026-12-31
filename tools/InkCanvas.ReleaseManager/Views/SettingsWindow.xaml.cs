using System.Text.RegularExpressions;
using System.Windows;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.Models;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class SettingsWindow : Window
    {
        private static readonly Regex RepositoryPattern = new Regex(
            @"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$",
            RegexOptions.Compiled);
        private readonly ReleaseManagerSettings _original;

        internal SettingsWindow(ReleaseManagerSettings current)
        {
            InitializeComponent();
            _original = current;
            SourceRepositoryBox.Text = current.SourceRepository;
            ReleaseRepositoryBox.Text = current.ReleaseRepository;
            PolicyBranchBox.Text = current.PolicyBranch;
            WorkflowFileBox.Text = current.WorkflowFile;
        }

        internal ReleaseManagerSettings UpdatedSettings { get; private set; }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            string source = (SourceRepositoryBox.Text ?? string.Empty).Trim();
            string release = (ReleaseRepositoryBox.Text ?? string.Empty).Trim();
            string branch = (PolicyBranchBox.Text ?? string.Empty).Trim();
            string workflow = (WorkflowFileBox.Text ?? string.Empty).Trim();
            if (!RepositoryPattern.IsMatch(source) || !RepositoryPattern.IsMatch(release))
            {
                ShowError(Loc.Get("Settings_ErrorRepository"));
                return;
            }
            if (string.IsNullOrWhiteSpace(branch) || branch.IndexOfAny(new[] { ' ', '\t', '\r', '\n' }) >= 0)
            {
                ShowError(Loc.Get("Settings_ErrorBranch"));
                return;
            }
            if (string.IsNullOrWhiteSpace(workflow) || workflow.IndexOfAny(new[] { '\\', ' ', '\t' }) >= 0 ||
                !workflow.EndsWith(".yml", System.StringComparison.OrdinalIgnoreCase) &&
                !workflow.EndsWith(".yaml", System.StringComparison.OrdinalIgnoreCase))
            {
                ShowError(Loc.Get("Settings_ErrorWorkflow"));
                return;
            }

            UpdatedSettings = new ReleaseManagerSettings
            {
                OAuthClientId = _original.OAuthClientId,
                RememberToken = _original.RememberToken,
                LastPolicyPath = _original.LastPolicyPath,
                SourceRepository = source,
                ReleaseRepository = release,
                PolicyBranch = branch,
                WorkflowFile = workflow,
                DeveloperPlatformBaseUrl = _original.DeveloperPlatformBaseUrl,
                DeveloperPlatformSiteUrl = _original.DeveloperPlatformSiteUrl,
                DeveloperSoftwareId = _original.DeveloperSoftwareId,
                DeveloperServiceName = _original.DeveloperServiceName,
                AnnouncementToken = _original.AnnouncementToken
            };
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }

        private void ShowError(string message)
        {
            ErrorText.Text = message;
            ErrorText.Visibility = Visibility.Visible;
        }
    }
}
