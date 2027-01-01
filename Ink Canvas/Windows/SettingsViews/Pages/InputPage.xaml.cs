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
        private bool _isAdministrator;

        public InputPage()
        {
            InitializeComponent();
            Loaded += InputPage_Loaded;
        }

        private void InputPage_Loaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;
            _isAdministrator = AppRestartHelper.IsRunningAsAdmin();
            CardUseRawInputHelper.Visibility =
                _isAdministrator ? Visibility.Collapsed : Visibility.Visible;

            var input = SettingsManager.Settings?.Input;
            var requestedProvider = InkWetInkRouteResolver.GetRequestedInputProvider(SettingsManager.Settings);
            ComboBoxInputMode.SelectedIndex = requestedProvider == InkInputProvider.RawInput ? 1 : 0;
            if (ComboBoxInputMode.Items.Count > 0
                && ComboBoxInputMode.Items[0] is ComboBoxItem pointerItem)
            {
                pointerItem.Content = "WPF 原生输入";
            }
            ToggleUseRawInputHelper.IsOn = input?.UseRawInputHelper == true;
            UpdateSummary();

            _isLoaded = true;
        }

        private void ComboBoxInputMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;

            var input = SettingsManager.Settings?.Input;
            if (input == null) return;

            input.InputProvider = ComboBoxInputMode.SelectedIndex == 1
                ? InkInputProvider.RawInput
                : InkInputProvider.Wpf;
            input.UseRawInputStack = input.InputProvider == InkInputProvider.RawInput;
            input.RawInputSuspendedForWinRTInk = false;
            SettingsManager.SaveSettingsToFile();
            var mainWindow = Application.Current?.MainWindow as MainWindow;
            mainWindow?.ApplyRawInputModeChange();
            mainWindow?.EnsureRealtimeStylusPipelineBinding();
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
            var mainWindow = Application.Current?.MainWindow as MainWindow;
            var route = mainWindow?.ResolveCurrentInkWetInkRoute()
                        ?? InkWetInkRouteResolver.Resolve(
                            SettingsManager.Settings,
                            MainWindow.IsWinRtInkPlatformSupported);
            string fallbackSuffix = route.HasFallback
                ? $"（{route.FallbackReason}）"
                : string.Empty;
            if (route.UsesWinRtInk)
            {
                string savedInput = InkWetInkRouteResolver.GetRequestedInputProvider(SettingsManager.Settings)
                    == InkInputProvider.RawInput ? "RawInput" : "WPF 原生";
                TextBlockInputSummary.Text =
                    $"当前：系统 Pointer / WM_POINTER → WinRT InkPresenter；保存的备用输入：{savedInput}";
            }
            else if (route.EffectiveInputProvider == InkInputProvider.RawInput)
            {
                string rawSummary = _isAdministrator
                    ? "当前：RawInput 输入栈（管理员权限，进程内线程）"
                    : input?.UseRawInputHelper == true
                        ? "当前：RawInput 输入栈（高权限 helper + 共享内存；启动失败自动回退进程内）"
                        : "当前：RawInput 输入栈（进程内线程）";
                TextBlockInputSummary.Text =
                    rawSummary + " → WPF 自绘湿墨" + fallbackSuffix;
            }
            else
            {
                string backend = route.UsesWpfCustomWetInk ? "WPF 自绘湿墨" : "WPF InkCanvas 原生湿墨";
                TextBlockInputSummary.Text =
                    $"当前：WPF 原生输入 → {backend}{fallbackSuffix}";
            }
        }
    }
}
