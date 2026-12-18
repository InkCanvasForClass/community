using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Microsoft.Win32;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class VideoBoothMenuPage : SettingsPageBase
    {
        private bool _isLoaded;
        private bool _suppress;

        public VideoBoothMenuPage()
        {
            InitializeComponent();
            Loaded += (_, __) => LoadSettings();
        }

        private void LoadSettings()
        {
            _suppress = true;
            _isLoaded = false;

            var settings = SettingsManager.Settings;
            if (settings?.Canvas != null)
            {
                var modeIndex = Math.Clamp((int)settings.Canvas.VideoBoothMode, 0, 2);
                ComboBoxVideoBoothMode.SelectedIndex = modeIndex;
                CustomBoothPathText.Text = settings.Canvas.VideoBoothCustomAppPath ?? string.Empty;
                CustomBoothArgsTextBox.Text = settings.Canvas.VideoBoothCustomAppArgs ?? string.Empty;
                UpdateVideoBoothModeUI(modeIndex);
            }

            if (settings?.Automation != null)
            {
                CardEnablePhotoCorrection.IsOn = settings.Automation.IsEnablePhotoCorrection;
                ComboBoxCorrectionAcceleration.SelectedIndex =
                    Math.Clamp((int)settings.Automation.PhotoCorrectionAcceleration, 0, 2);
                CardEnableScan.IsOn = settings.Automation.IsEnableScanMode;
                ComboBoxScanColorMode.SelectedIndex =
                    Math.Clamp((int)settings.Automation.ScanColorMode, 0, 2);
            }

            _suppress = false;
            _isLoaded = true;
        }

        private void UpdateVideoBoothModeUI(int modeIndex)
        {
            var isCustom = modeIndex == 2;
            if (ExpanderVideoBoothMode != null && isCustom)
                ExpanderVideoBoothMode.IsExpanded = true;
            if (CardCustomBoothPath != null)
                CardCustomBoothPath.IsEnabled = isCustom;
            if (CardCustomBoothArgs != null)
                CardCustomBoothArgs.IsEnabled = isCustom;
        }

        private void ComboBoxVideoBoothMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var index = ComboBoxVideoBoothMode.SelectedIndex;
            UpdateVideoBoothModeUI(index);
            if (!_isLoaded || _suppress || index < 0 || index > 2) return;

            SettingsManager.Settings.Canvas.VideoBoothMode = (VideoBoothMode)index;
            SettingsManager.SaveSettingsToFile();
            RefreshMainWindow();
        }

        private void ExpanderVideoBoothMode_Expanded(object sender, EventArgs e)
        {
            if (ComboBoxVideoBoothMode?.SelectedIndex != 2 && ExpanderVideoBoothMode != null)
                ExpanderVideoBoothMode.IsExpanded = false;
        }

        private void SelectCustomBoothPath_Click(object sender, RoutedEventArgs e)
        {
            var filter = CanvasStrings.Canvas_CustomBoothAppFilter;
            if (string.IsNullOrWhiteSpace(filter))
                filter = "Executable files (*.exe)|*.exe|All files (*.*)|*.*";

            var dialog = new OpenFileDialog
            {
                Filter = filter,
                Title = CanvasStrings.Canvas_SelectCustomBoothApp
            };

            if (dialog.ShowDialog() != true) return;
            SettingsManager.Settings.Canvas.VideoBoothCustomAppPath = dialog.FileName;
            CustomBoothPathText.Text = dialog.FileName;
            SettingsManager.SaveSettingsToFile();
        }

        private void TestLaunchCustomBooth_Click(object sender, RoutedEventArgs e)
        {
            SoftwareLauncher.LaunchCustomBooth(
                SettingsManager.Settings?.Canvas?.VideoBoothCustomAppPath,
                SettingsManager.Settings?.Canvas?.VideoBoothCustomAppArgs);
        }

        private void CustomBoothArgsTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (!_isLoaded || _suppress) return;
            SettingsManager.Settings.Canvas.VideoBoothCustomAppArgs =
                CustomBoothArgsTextBox.Text?.Trim() ?? string.Empty;
            SettingsManager.SaveSettingsToFile();
        }

        private void CardEnablePhotoCorrection_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || _suppress) return;
            SettingsManager.Settings.Automation.IsEnablePhotoCorrection = CardEnablePhotoCorrection.IsOn;
            SettingsManager.SaveSettingsToFile();
            RefreshMainWindow();
        }

        private void ComboBoxCorrectionAcceleration_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || _suppress) return;
            var index = ComboBoxCorrectionAcceleration.SelectedIndex;
            if (index < 0 || index > 2) return;

            var requested = (PhotoCorrectionAccelerationMode)index;
            var mainWindow = Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault();
            var effective = mainWindow != null
                ? mainWindow.ApplyVideoBoothPhotoCorrectionAccelerationMode(requested)
                : PaperDetectAccelerationResolver.ResolveEffective(requested);

            SettingsManager.Settings.Automation.PhotoCorrectionAcceleration = effective;
            SettingsManager.SaveSettingsToFile();
            if ((int)effective != index)
            {
                _suppress = true;
                ComboBoxCorrectionAcceleration.SelectedIndex = (int)effective;
                _suppress = false;
            }
            RefreshMainWindow();
        }

        private void CardEnableScan_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || _suppress) return;
            SettingsManager.Settings.Automation.IsEnableScanMode = CardEnableScan.IsOn;
            SettingsManager.SaveSettingsToFile();
            RefreshMainWindow();
        }

        private void ComboBoxScanColorMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || _suppress) return;
            var index = Math.Max(0, ComboBoxScanColorMode.SelectedIndex);
            SettingsManager.Settings.Automation.ScanColorMode = (ScanColorMode)index;
            SettingsManager.SaveSettingsToFile();
            RefreshMainWindow();
        }

        private static void RefreshMainWindow()
        {
            Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault()
                ?.RefreshVideoBoothSettingsFromSettings();
        }
    }
}
