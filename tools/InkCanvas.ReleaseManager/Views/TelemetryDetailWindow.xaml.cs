using System.Windows;
using InkCanvas.ReleaseManager.Localization;
using InkCanvas.ReleaseManager.ViewModels;

namespace InkCanvas.ReleaseManager.Views
{
    public partial class TelemetryDetailWindow : Window
    {
        internal TelemetryDetailWindow(TelemetryDataRowViewModel row)
            : this(
                Loc.Get("Telemetry_DetailTitle"),
                row.MetaText + " \u00b7 " + row.TimestampText,
                row.GetFullContent())
        {
        }

        internal TelemetryDetailWindow(
            string title,
            string meta,
            string content)
        {
            InitializeComponent();
            string resolvedTitle = string.IsNullOrWhiteSpace(title)
                ? Loc.Get("Telemetry_DetailTitle")
                : title;
            Title = resolvedTitle;
            TitleText.Text = resolvedTitle;
            MetaText.Text = meta ?? string.Empty;
            ContentText.Text = content ?? string.Empty;
        }

        private void CloseButton_Click(object sender, RoutedEventArgs e)
        {
            Close();
        }
    }
}
