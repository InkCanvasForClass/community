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

        public InputPage()
        {
            InitializeComponent();
            Loaded += InputPage_Loaded;
        }

        private void InputPage_Loaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;

            var input = SettingsManager.Settings?.Input;
            ComboBoxInputMode.SelectedIndex = input == null || input.UseRawInputStack ? 1 : 0;
            UpdateSummary();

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
