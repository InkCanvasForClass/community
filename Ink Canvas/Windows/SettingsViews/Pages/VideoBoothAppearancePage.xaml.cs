using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Linq;
using System.Windows;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class VideoBoothAppearancePage : SettingsPageBase
    {
        private bool _isLoaded;
        private bool _suppress;

        public VideoBoothAppearancePage()
        {
            InitializeComponent();
            Loaded += (_, __) =>
            {
                LoadSettings();
                SliderTouchHelper.AddTouchSupportToAllSliders(this);
            };
        }

        private void LoadSettings()
        {
            _suppress = true;
            _isLoaded = false;

            var canvas = SettingsManager.Settings?.Canvas;
            if (canvas != null)
            {
                CardMirrorHorizontal.IsOn = canvas.VideoPresenterMirrorHorizontal;
                CardMirrorVertical.IsOn = canvas.VideoPresenterMirrorVertical;
                VideoBoothMenuOpacitySlider.Value =
                    Math.Clamp(canvas.VideoPresenterMenuOpacity, 0.5, 1.0);
            }
            UpdateOpacityText();

            _suppress = false;
            _isLoaded = true;
        }

        private void MirrorToggle_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded || _suppress) return;
            var canvas = SettingsManager.Settings?.Canvas;
            if (canvas == null) return;

            canvas.VideoPresenterMirrorHorizontal = CardMirrorHorizontal.IsOn;
            canvas.VideoPresenterMirrorVertical = CardMirrorVertical.IsOn;
            SettingsManager.SaveSettingsToFile();
            RefreshMainWindow();
        }

        private void VideoBoothMenuOpacitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateOpacityText();
            if (!_isLoaded || _suppress) return;

            var canvas = SettingsManager.Settings?.Canvas;
            if (canvas == null) return;

            var value = Math.Round(e.NewValue, 2);
            canvas.VideoPresenterMenuOpacity = value;
            SettingsManager.SaveSettingsToFile();
            SettingsActionHub.OnVideoPresenterMenuOpacityChanged(value);
        }

        private void UpdateOpacityText()
        {
            if (VideoBoothMenuOpacityText == null || VideoBoothMenuOpacitySlider == null) return;
            VideoBoothMenuOpacityText.Text = $"{VideoBoothMenuOpacitySlider.Value:F2}";
        }

        private void OpenWhiteboardToolbarAppearance_Click(object sender, RoutedEventArgs e)
        {
            (Window.GetWindow(this) as ISettingsPageHost)?.NavigateToPage("BoardAppearancePage");
        }

        private static void RefreshMainWindow()
        {
            Application.Current?.Windows.OfType<MainWindow>().FirstOrDefault()
                ?.RefreshVideoBoothSettingsFromSettings();
        }
    }
}
