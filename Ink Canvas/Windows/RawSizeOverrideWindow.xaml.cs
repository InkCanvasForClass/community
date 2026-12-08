using Ink_Canvas.Ink;
using System;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 置顶调试窗：把 raw 触点宽高强制替换成输入值。
    /// 支持覆盖换算后的 DIP 尺寸，或覆盖设备原始计数后再走正常换算。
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

            ModeCombo.SelectedIndex = RawSizeOverride.Mode == RawSizeOverrideMode.Raw ? 1 : 0;
            if (RawSizeOverride.Width > 0)
                WidthBox.Text = RawSizeOverride.Width.ToString("0.###", CultureInfo.CurrentCulture);
            if (RawSizeOverride.Height > 0)
                HeightBox.Text = RawSizeOverride.Height.ToString("0.###", CultureInfo.CurrentCulture);

            ApplyCore();
        }

        private void ApplyState(object sender, RoutedEventArgs e) => ApplyCore();

        private void TextChangedState(object sender, TextChangedEventArgs e) => ApplyCore();

        private void ModeChanged(object sender, SelectionChangedEventArgs e) => ApplyCore();

        private void ApplyCore()
        {
            if (EnableCheck == null || WidthBox == null || HeightBox == null || ModeCombo == null) return;

            RawSizeOverride.Mode = ModeCombo.SelectedIndex == 1
                ? RawSizeOverrideMode.Raw
                : RawSizeOverrideMode.Dip;
            bool rawMode = RawSizeOverride.Mode == RawSizeOverrideMode.Raw;

            if (WidthLabel != null) WidthLabel.Text = rawMode ? "宽 (raw)" : "宽 (DIP)";
            if (HeightLabel != null) HeightLabel.Text = rawMode ? "高 (raw)" : "高 (DIP)";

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
                        ? $"覆盖中：{width:F1}×{height:F1} {(rawMode ? "raw" : "DIP")}"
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
