using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Windows;
using MessageBox = System.Windows.MessageBox;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class PalmEraserPage : SettingsPageBase
    {
        public PalmEraserPage()
        {
            InitializeComponent();
            Loaded += PalmEraserPage_Loaded;
        }

        private void PalmEraserPage_Loaded(object sender, RoutedEventArgs e)
        {
            var settings = SettingsManager.Settings;
            if (settings?.Canvas == null) return;

            UpdateCalibrationStatus();
            UpdateSizeMultiplierText(settings.Canvas.PalmSizeMultiplier);
            SliderTouchHelper.AddTouchSupportToAllSliders(this);
        }

        private void OpenAdvancedSettings_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is ISettingsPageHost host)
                host.NavigateToPage("PalmEraserAdvancedPage");
        }

        private void UpdateSizeMultiplierText(double value)
        {
            if (PalmSizeMultiplierText != null)
                PalmSizeMultiplierText.Text = $"×{value:0.00}";
        }

        private void PalmSizeMultiplierSlider_ValueChanged(
            object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSizeMultiplierText(e.NewValue);
        }

        private void CalibrationButton_Click(object sender, RoutedEventArgs e)
        {
            GetMainWindow()?.ResetTouchCalibrationInput();
            if (Window.GetWindow(this) is ISettingsPageHost host)
                host.NavigateToPage("TouchCalibrationPage");
        }

        private void ClearCalibration_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show(
                    AdvancedStrings.GetString("CalibrationClearConfirm"),
                    AdvancedStrings.CalibrationTitle,
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes)
            {
                return;
            }

            if (!SettingsManager.TrySaveCalibration(null))
                TextCalibrateStatus.Text = AdvancedStrings.GetString("CalibrationSaveFailed");
            else
                UpdateCalibrationStatus();
        }

        private void UpdateCalibrationStatus()
        {
            var record = SettingsManager.Settings.Advanced.TouchCalibration;
            string key;
            if (record?.IsValid() == true)
            {
                var window = GetMainWindow() ?? Window.GetWindow(this);
                key = record.Environment.Matches(
                    Ink.TouchCalibrationDisplay.Capture(window, record.Environment.Source))
                    ? "CalibrationSaved"
                    : "CalibrationMismatch";
                CalibrationCard.Header = "重新校准";
                CalibrationButton.Content = "重新校准";
            }
            else
            {
                key = "CalibrationNone";
                CalibrationCard.Header = "开始校准";
                CalibrationButton.Content = "开始校准";
            }

            TextCalibrateStatus.Text = AdvancedStrings.GetString(key);
        }

        private MainWindow GetMainWindow() => Application.Current.MainWindow as MainWindow;
    }
}
