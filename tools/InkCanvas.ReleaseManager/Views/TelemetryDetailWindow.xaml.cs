using System.Windows;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.ViewModels;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class TelemetryDetailWindow : Window
    {
        internal TelemetryDetailWindow(TelemetryDataRowViewModel row)
        {
            InitializeComponent();
            Title = Loc.Get("Telemetry_DetailTitle");
            MetaText.Text = row.MetaText + " · " + row.TimestampText;
            ContentText.Text = row.FullContent;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
