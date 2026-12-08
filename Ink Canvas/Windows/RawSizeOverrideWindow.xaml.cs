using Ink_Canvas.Ink;
using System;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 置顶调试窗：把 raw 触点换算后的宽/高强制替换成输入值。
    /// 全部由控件事件驱动，不使用任何定时器。
    /// </summary>
    public partial class RawSizeOverrideWindow : Window
    {
        public RawSizeOverrideWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            Left = Math.Max(SystemParameters.WorkArea.Left + 16,
                SystemParameters.WorkArea.Right - ActualWidth - 24);
            Top = SystemParameters.WorkArea.Top + 72;
            ApplyCore();
        }

        private void ApplyState(object sender, RoutedEventArgs e) => ApplyCore();

        private void TextChangedState(object sender, TextChangedEventArgs e) => ApplyCore();

        private void ApplyCore()
        {
            if (EnableCheck == null || WidthBox == null || HeightBox == null) return;

            bool enabled = EnableCheck.IsChecked == true;
            bool widthOk = double.TryParse(WidthBox.Text, out double width) && width > 0;
            bool heightOk = double.TryParse(HeightBox.Text, out double height) && height > 0;

            RawSizeOverride.Width = widthOk ? width : 0;
            RawSizeOverride.Height = heightOk ? height : 0;
            RawSizeOverride.Enabled = enabled && widthOk && heightOk;

            if (StatusText != null)
            {
                StatusText.Text = !enabled
                    ? "未启用"
                    : RawSizeOverride.Enabled
                        ? $"覆盖中：{width:F1}×{height:F1} DIP"
                        : "输入无效，覆盖未生效";
            }
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnClosed(object sender, EventArgs e)
        {
            RawSizeOverride.Enabled = false;
        }
    }
}
