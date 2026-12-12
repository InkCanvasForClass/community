using System.Windows;
using System.Windows.Controls;
using Ink_Canvas.Helpers;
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
        private bool _isAdministrator;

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
            _isAdministrator = AppRestartHelper.IsRunningAsAdmin();
            CardUseRawInputHelper.Visibility =
                _isAdministrator ? Visibility.Collapsed : Visibility.Visible;

            var input = SettingsManager.Settings?.Input;
            ComboBoxInputMode.SelectedIndex = input == null || input.UseRawInputStack ? 1 : 0;
            bool winRtInk = SettingsManager.Settings?.Canvas?.UseWinRTInk == true;
            if (ComboBoxInputMode.Items.Count > 0
                && ComboBoxInputMode.Items[0] is ComboBoxItem pointerItem)
            {
                pointerItem.Content = winRtInk
                    ? "系统 Pointer（WinRT 墨迹）"
                    : "WPF 原生输入";
            }
            ToggleUseRawInputHelper.IsOn = input?.UseRawInputHelper == true;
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
            input.RawInputSuspendedForWinRTInk = false;
            var mainWindow = Application.Current?.MainWindow as MainWindow;
            if (input.UseRawInputStack && SettingsManager.Settings.Canvas?.UseWinRTInk == true)
            {
                // 输入模式选择 RawInput 时同步关闭 WinRT 湿墨，避免下一次工具切换又自动关掉 RawInput。
                SettingsManager.Settings.Canvas.UseWinRTInk = false;
            }
            SettingsManager.SaveSettingsToFile();
            mainWindow?.SyncWinRTInkPipelineWithLogicalTool();
            mainWindow?.ApplyRawInputModeChange();
            UpdateSummary();
        }

        private void ToggleUseRawInputHelper_Toggled(object sender, RoutedEventArgs e)
        {
            if (_isLoaded)
                UpdateSummary();
        }

        private void UpdateSummary()
        {
            var input = SettingsManager.Settings?.Input;
            bool raw = input?.UseRawInputStack != false;
            bool winRtInk = SettingsManager.Settings?.Canvas?.UseWinRTInk == true;
            if (raw)
            {
                TextBlockInputSummary.Text = _isAdministrator
                    ? "当前：RawInput 输入栈（管理员权限，进程内线程）"
                    : input?.UseRawInputHelper == true
                        ? "当前：RawInput 输入栈（高权限 helper + 共享内存；启动失败自动回退进程内）"
                        : "当前：RawInput 输入栈（进程内线程）";
            }
            else if (winRtInk)
            {
                TextBlockInputSummary.Text =
                    "当前：系统 Pointer → WinRT InkPresenter 覆盖层（不走 WPF 触摸）";
            }
            else
            {
                TextBlockInputSummary.Text = "当前：WPF 原生触摸（已生效）";
            }
        }
    }
}
