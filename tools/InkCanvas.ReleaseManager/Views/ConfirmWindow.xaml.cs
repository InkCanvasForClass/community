using System.Windows;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class ConfirmWindow : Window
    {
        internal ConfirmWindow(
            string title,
            string message,
            string confirmText,
            bool danger = false,
            string detail = null)
        {
            InitializeComponent();
            Title = title;
            TitleText.Text = title;
            MessageText.Text = message;
            ConfirmButton.Content = confirmText;
            if (danger)
                ConfirmButton.Style = (Style)FindResource("DangerButton");
            if (!string.IsNullOrWhiteSpace(detail))
            {
                DetailText.Text = detail;
                DetailBorder.Visibility = Visibility.Visible;
            }
        }

        private void ConfirmButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = true;
        }

        private void CancelButton_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
        }
    }
}
