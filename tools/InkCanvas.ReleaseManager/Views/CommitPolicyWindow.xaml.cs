using System.Windows;
using InkCanvas.ReleaseManager.Localization;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class CommitPolicyWindow : Window
    {
        internal CommitPolicyWindow(
            string repository,
            string branch,
            string filePath,
            long revision,
            string suggestedMessage)
        {
            InitializeComponent();
            SummaryText.Text = Loc.Format(
                "Commit_Summary",
                filePath,
                revision,
                repository,
                branch);
            MessageBox.Text = suggestedMessage ?? string.Empty;
        }

        internal string CommitMessage { get; private set; }

        private void CommitButton_Click(object sender, RoutedEventArgs e)
        {
            string message = (MessageBox.Text ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(message))
            {
                ErrorText.Text = Loc.Get("Commit_ErrorEmpty");
                ErrorText.Visibility = Visibility.Visible;
                return;
            }
            CommitMessage = message;
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
