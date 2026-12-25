using Ink_Canvas.Helpers;
using Ink_Canvas.Ink;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        private static RawSizeOverrideWindow _activeInstance;
        private bool _applyingPreset;

        public static bool IsOpen => _activeInstance?.IsVisible == true;

        public static void ShowOrActivate()
        {
            if (_activeInstance?.IsVisible == true)
            {
                _activeInstance.Activate();
                return;
            }

            var window = new RawSizeOverrideWindow();
            _activeInstance = window;
            window.Closed += (_, _) =>
            {
                if (ReferenceEquals(_activeInstance, window))
                    _activeInstance = null;
            };
            window.Show();
        }

        public RawSizeOverrideWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            HandyThemeHelper.ApplyToWindow(this, SettingsManager.Settings);

            Left = Math.Max(SystemParameters.WorkArea.Left + 16,
                SystemParameters.WorkArea.Right - ActualWidth - 24);
            Top = SystemParameters.WorkArea.Top + 72;

            bool rawMode = RawSizeOverride.Mode == RawSizeOverrideMode.Raw;
            RawModeRadio.IsChecked = rawMode;
            DipModeRadio.IsChecked = !rawMode;

            if (RawSizeOverride.Width > 0)
                WidthBox.Text = RawSizeOverride.Width.ToString("0.###", CultureInfo.CurrentCulture);
            if (RawSizeOverride.Height > 0)
                HeightBox.Text = RawSizeOverride.Height.ToString("0.###", CultureInfo.CurrentCulture);

            LoadPresets();
            ApplyCore();
        }

        private void ApplyState(object sender, RoutedEventArgs e) => ApplyCore();

        private void TextChangedState(object sender, TextChangedEventArgs e) => ApplyCore();

        private void ModeChanged(object sender, RoutedEventArgs e) => ApplyCore();

        private void ApplyCore()
        {
            if (EnableCheck == null || WidthBox == null || HeightBox == null || RawModeRadio == null) return;

            bool rawMode = RawModeRadio.IsChecked == true;
            RawSizeOverride.Mode = rawMode ? RawSizeOverrideMode.Raw : RawSizeOverrideMode.Dip;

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

        private void LoadPresets()
        {
            if (PresetList == null) return;
            _applyingPreset = true;
            try
            {
                PresetList.Items.Clear();
                var presets = SettingsManager.Settings?.Input?.RawSizeOverridePresets;
                if (presets == null) return;
                foreach (var preset in presets)
                {
                    if (preset == null) continue;
                    PresetList.Items.Add(new ListBoxItem { Content = preset.Display, Tag = preset });
                }
            }
            finally
            {
                _applyingPreset = false;
            }
        }

        private void PresetList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_applyingPreset) return;
            if (PresetList.SelectedItem is not ListBoxItem item
                || item.Tag is not RawSizeOverridePreset preset)
                return;

            _applyingPreset = true;
            try
            {
                if (preset.Mode == 1) RawModeRadio.IsChecked = true;
                else DipModeRadio.IsChecked = true;
                WidthBox.Text = preset.Width.ToString("0.###", CultureInfo.CurrentCulture);
                HeightBox.Text = preset.Height.ToString("0.###", CultureInfo.CurrentCulture);
            }
            finally
            {
                _applyingPreset = false;
            }
            ApplyCore();
        }

        private void SavePreset_Click(object sender, RoutedEventArgs e)
        {
            var input = SettingsManager.Settings?.Input;
            if (input == null) return;
            if (!double.TryParse(WidthBox.Text, out double width) || width <= 0) return;
            if (!double.TryParse(HeightBox.Text, out double height) || height <= 0) return;

            int mode = RawModeRadio.IsChecked == true ? 1 : 0;
            if (input.RawSizeOverridePresets == null)
                input.RawSizeOverridePresets = new List<RawSizeOverridePreset>();

            var existing = input.RawSizeOverridePresets.FirstOrDefault(p => p != null
                && p.Mode == mode
                && Math.Abs(p.Width - width) < 0.001
                && Math.Abs(p.Height - height) < 0.001);
            if (existing != null)
            {
                StatusText.Text = "该快捷值已存在";
                return;
            }

            var added = new RawSizeOverridePreset
            {
                Name = $"{width:0.#}×{height:0.#}",
                Mode = mode,
                Width = width,
                Height = height
            };
            input.RawSizeOverridePresets.Add(added);
            if (!SettingsManager.TrySaveSettingsToFile())
            {
                input.RawSizeOverridePresets.Remove(added);
                StatusText.Text = "保存失败，快捷值未写入";
                return;
            }
            LoadPresets();
            StatusText.Text = "快捷值已保存";
        }

        private void DeletePreset_Click(object sender, RoutedEventArgs e)
        {
            var input = SettingsManager.Settings?.Input;
            if (input?.RawSizeOverridePresets == null) return;
            if (PresetList.SelectedItem is not ListBoxItem item
                || item.Tag is not RawSizeOverridePreset preset)
                return;

            int index = input.RawSizeOverridePresets.IndexOf(preset);
            if (index < 0) return;
            input.RawSizeOverridePresets.RemoveAt(index);
            if (!SettingsManager.TrySaveSettingsToFile())
            {
                input.RawSizeOverridePresets.Insert(index, preset);
                StatusText.Text = "删除保存失败，快捷值已恢复";
                return;
            }
            LoadPresets();
            StatusText.Text = "快捷值已删除";
        }

        private void Close_Click(object sender, RoutedEventArgs e) => Close();

        private void OnClosed(object sender, EventArgs e)
        {
            RawSizeOverride.Enabled = false;
        }
    }
}
