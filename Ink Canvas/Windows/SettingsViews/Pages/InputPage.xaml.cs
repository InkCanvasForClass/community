using System.Windows;
using System.Windows.Controls;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    /// <summary>
    /// 输入设置页：在 WPF 原生触摸和 RawInput 输入栈之间二选一。
    /// 两种模式互斥，切换后重启应用生效。
    /// </summary>
    public partial class InputPage : SettingsPageBase
    {
        private bool _isLoaded;
        private static Ink_Canvas.Windows.RawSizeOverrideWindow _rawSizeOverrideWindow;
        private bool _syncingRawSizeSwitch;

        public InputPage()
        {
            InitializeComponent();
            Loaded += InputPage_Loaded;
        }

        private void ToggleRawSizeOverrideWindow_Toggled(object sender, RoutedEventArgs e)
        {
            if (_syncingRawSizeSwitch) return;

            if (ToggleRawSizeOverrideWindow.IsOn)
                ShowRawSizeOverrideWindow();
            else
                CloseRawSizeOverrideWindow();
        }

        private void ShowRawSizeOverrideWindow()
        {
            if (_rawSizeOverrideWindow != null && _rawSizeOverrideWindow.IsVisible)
            {
                _rawSizeOverrideWindow.Activate();
                return;
            }

            // 不设 Owner：窗口独立于设置窗口，设置窗口关闭后仍保持置顶。
            _rawSizeOverrideWindow = new Ink_Canvas.Windows.RawSizeOverrideWindow();
            _rawSizeOverrideWindow.Closed += (_, _) =>
            {
                _rawSizeOverrideWindow = null;
                _syncingRawSizeSwitch = true;
                try
                {
                    if (ToggleRawSizeOverrideWindow != null)
                        ToggleRawSizeOverrideWindow.IsOn = false;
                }
                finally
                {
                    _syncingRawSizeSwitch = false;
                }
            };
            _rawSizeOverrideWindow.Show();
        }

        private void CloseRawSizeOverrideWindow()
        {
            var window = _rawSizeOverrideWindow;
            _rawSizeOverrideWindow = null;
            if (window != null && window.IsVisible)
                window.Close();
        }

        private void InputPage_Loaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;

            var input = SettingsManager.Settings?.Input;
            ComboBoxInputMode.SelectedIndex = input == null || input.UseRawInputStack ? 1 : 0;
            UpdateSummary();

            _syncingRawSizeSwitch = true;
            try
            {
                ToggleRawSizeOverrideWindow.IsOn =
                    _rawSizeOverrideWindow != null && _rawSizeOverrideWindow.IsVisible;
            }
            finally
            {
                _syncingRawSizeSwitch = false;
            }

            _isLoaded = true;
        }

        private void ComboBoxInputMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;

            var input = SettingsManager.Settings?.Input;
            if (input == null) return;

            input.Mode = ComboBoxInputMode.SelectedIndex;
            SettingsManager.SaveSettingsToFile();
            (Application.Current?.MainWindow as MainWindow)?.ApplyRawInputModeChange();
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            bool raw = SettingsManager.Settings?.Input?.UseRawInputStack != false;
            TextBlockInputSummary.Text = raw
                ? "当前：RawInput 输入栈（已生效）"
                : "当前：WPF 原生触摸（已生效）";
        }
    }
}
