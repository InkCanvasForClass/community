using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class AppearancePage : SettingsPageBase
    {
        private bool _isLoaded = false;
        private bool _isApplyingLanguageFromSettings = false;
        private bool _isApplyingUIFontFromSettings = false;

        public AppearancePage()
        {
            InitializeComponent();
            Loaded += Page_Loaded;
            Unloaded += Page_Unloaded;
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettings();
            _isLoaded = true;
            SliderTouchHelper.AddTouchSupportToAllSliders(this);
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            _isLoaded = false;
        }

        private void LoadSettings()
        {
            var settings = SettingsManager.Settings;
            if (settings?.Appearance == null) return;

            ComboBoxTheme.SelectedIndex = settings.Appearance.Theme;
            SelectComboBoxItemByTag(ComboBoxWindowBackdrop, settings.Appearance.WindowBackdrop);
            WindowBackdropOpacitySlider.Value =
                WindowBackdropHelper.NormalizeBackdropOpacity(settings.Appearance.WindowBackdropOpacity);
            UpdateWindowBackdropOpacityText();
            SwitchRealtimeWindowEffects.IsOn = settings.Appearance.EnableRealtimeWindowEffects;
            // 开关只对 Win10 有意义：Win11 有原生系统背景，不需要传统 AccentPolicy 实时效果。
            CardRealtimeWindowEffects.Visibility = Environment.OSVersion.Version.Build >= 22000
                ? Visibility.Collapsed
                : Visibility.Visible;
            // 按当前 Windows 版本把系统不支持的效果置灰（悬停提示所需的最低版本号）。
            Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdropSupportStates(ComboBoxWindowBackdrop);

            _isApplyingLanguageFromSettings = true;
            try
            {
                var lang = settings.Appearance.Language ?? string.Empty;
                SelectComboBoxItemByTag(ComboBoxLanguage, lang);
            }
            finally
            {
                _isApplyingLanguageFromSettings = false;
            }

            _isApplyingUIFontFromSettings = true;
            try
            {
                LoadUIFontItems();
                SelectComboBoxItemByTag(ComboBoxUIFont, settings.Appearance.GlobalUIFontFamily);
            }
            finally
            {
                _isApplyingUIFontFromSettings = false;
            }
        }

        private void LoadUIFontItems()
        {
            ComboBoxUIFont.Items.Clear();
            AddUIFontItem(ThemeStrings.Theme_UIFont_Default, GlobalFontHelper.DefaultUIFontFamily);
            foreach (var preset in GlobalFontHelper.PresetFonts)
                AddUIFontItem(preset.Key, preset.Value);
            foreach (var entry in (SettingsManager.Settings.Appearance.ImportedUIFonts
                         ?? Enumerable.Empty<string>()))
                AddUIFontItem(GlobalFontHelper.GetImportedDisplayName(entry), entry);
        }

        private void AddUIFontItem(string display, string tag)
        {
            var item = new ComboBoxItem { Content = display, Tag = tag };
            item.FontFamily = GlobalFontHelper.Resolve(tag);
            ComboBoxUIFont.Items.Add(item);
        }

        private static void SelectComboBoxItemByTag(ComboBox comboBox, string tag)
        {
            if (comboBox == null) return;

            var selectedItem = comboBox.Items
                .OfType<ComboBoxItem>()
                .FirstOrDefault(item => string.Equals(item.Tag?.ToString(), tag, StringComparison.OrdinalIgnoreCase))
                ?? comboBox.Items.OfType<ComboBoxItem>().FirstOrDefault();

            comboBox.SelectedItem = selectedItem;
        }

        private static string GetSelectedComboBoxTag(ComboBox comboBox, string fallback)
        {
            return (comboBox?.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? fallback;
        }

        #region Theme & Language

        private void ComboBoxTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            try
            {
                SettingsManager.Settings.Appearance.Theme = ComboBoxTheme.SelectedIndex;
                SettingsManager.SaveSettingsToFile();
                SettingsActionHub.OnThemeChanged(ComboBoxTheme.SelectedIndex);
            }
            catch (Exception ex) { Debug.WriteLine($"切换主题时出错: {ex.Message}"); }
        }

        private void ComboBoxLanguage_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded || _isApplyingLanguageFromSettings) return;
            try
            {
                string language = GetSelectedComboBoxTag(ComboBoxLanguage, string.Empty);
                SettingsManager.Settings.Appearance.Language = language;
                SettingsManager.SaveSettingsToFile();
                SettingsActionHub.OnLanguageChanged(language);
            }
            catch (Exception ex) { Debug.WriteLine($"切换界面语言时出错: {ex.Message}"); }
        }

        private void ComboBoxWindowBackdrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            try
            {
                var backdrop = GetSelectedComboBoxTag(ComboBoxWindowBackdrop, "None");
                SettingsManager.Settings.Appearance.WindowBackdrop = backdrop;
                SettingsManager.SaveSettingsToFile();

                if (Window.GetWindow(this) is ISettingsPageHost host)
                {
                    host.ApplyWindowBackdrop(backdrop);
                }

                // 选中项变化后同步 ComboBox 的提示（已保存的旧值可能不被当前系统支持）。
                Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdropSupportStates(ComboBoxWindowBackdrop);
            }
            catch (Exception ex) { Debug.WriteLine($"切换窗口背景样式时出错: {ex.Message}"); }
        }

        private void SwitchRealtimeWindowEffects_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            try
            {
                SettingsManager.Settings.Appearance.EnableRealtimeWindowEffects =
                    SwitchRealtimeWindowEffects.IsOn;
                SettingsManager.SaveSettingsToFile();
            }
            catch (Exception ex) { Debug.WriteLine($"切换拖动实时效果时出错: {ex.Message}"); }
        }

        private void WindowBackdropOpacitySlider_ValueChanged(
            object sender,
            RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateWindowBackdropOpacityText();
            if (!_isLoaded) return;

            try
            {
                var value = Math.Round(WindowBackdropOpacitySlider.Value, 2);
                if (Math.Abs(WindowBackdropOpacitySlider.Value - value) > 0.0001)
                {
                    WindowBackdropOpacitySlider.Value = value;
                    return;
                }

                if (Math.Abs(SettingsManager.Settings.Appearance.WindowBackdropOpacity - value) < 0.0001)
                {
                    return;
                }

                SettingsManager.Settings.Appearance.WindowBackdropOpacity = value;
                SettingsManager.SaveSettingsToFile();
                SettingsActionHub.OnWindowBackdropOpacityChanged(value);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"调整窗口材质不透明度时出错: {ex.Message}");
            }
        }

        private void UpdateWindowBackdropOpacityText()
        {
            if (WindowBackdropOpacityText == null || WindowBackdropOpacitySlider == null) return;
            WindowBackdropOpacityText.Text = string.Format("{0:P0}", WindowBackdropOpacitySlider.Value);
        }

        private void ComboBoxUIFont_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            BtnRemoveFont.IsEnabled = GlobalFontHelper.IsImportedEntry(
                (ComboBoxUIFont.SelectedItem as ComboBoxItem)?.Tag?.ToString());
            if (!_isLoaded || _isApplyingUIFontFromSettings) return;
            try
            {
                var font = GetSelectedComboBoxTag(ComboBoxUIFont, GlobalFontHelper.DefaultUIFontFamily);
                SettingsManager.Settings.Appearance.GlobalUIFontFamily = font;
                SettingsManager.SaveSettingsToFile();
                SettingsActionHub.OnGlobalUIFontChanged(font);
            }
            catch (Exception ex) { LogHelper.WriteLogToFile($"切换界面字体时出错: {ex.Message}", LogHelper.LogType.Error); }
        }

        private void BtnImportFont_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dialog = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = "字体文件 (*.ttf;*.ttc)|*.ttf;*.ttc",
                    Multiselect = false,
                    CheckFileExists = true
                };
                if (dialog.ShowDialog() != true) return;

                var entries = GlobalFontHelper.ImportFont(dialog.FileName);
                if (entries == null || entries.Count == 0)
                {
                    MessageBox.Show(ThemeStrings.Theme_UIFont_ImportFailed, ThemeStrings.Theme_UIFontLabel,
                        MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                var imported = SettingsManager.Settings.Appearance.ImportedUIFonts ??= new List<string>();
                foreach (var entry in entries)
                    if (!imported.Contains(entry)) imported.Add(entry);
                var selected = entries[0];
                SettingsManager.Settings.Appearance.GlobalUIFontFamily = selected;
                SettingsManager.SaveSettingsToFile();

                _isApplyingUIFontFromSettings = true;
                try
                {
                    LoadUIFontItems();
                    SelectComboBoxItemByTag(ComboBoxUIFont, selected);
                }
                finally
                {
                    _isApplyingUIFontFromSettings = false;
                }
                SettingsActionHub.OnGlobalUIFontChanged(selected);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"导入字体时出错: {ex.Message}", LogHelper.LogType.Error);
                MessageBox.Show(ThemeStrings.Theme_UIFont_ImportFailed, ThemeStrings.Theme_UIFontLabel,
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void BtnRemoveFont_Click(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            try
            {
                var entry = (ComboBoxUIFont.SelectedItem as ComboBoxItem)?.Tag?.ToString();
                if (!GlobalFontHelper.IsImportedEntry(entry)) return;

                if (string.Equals(SettingsManager.Settings.Appearance.GlobalUIFontFamily, entry,
                        StringComparison.OrdinalIgnoreCase))
                {
                    SettingsManager.Settings.Appearance.GlobalUIFontFamily = GlobalFontHelper.DefaultUIFontFamily;
                    SettingsActionHub.OnGlobalUIFontChanged(GlobalFontHelper.DefaultUIFontFamily);
                    Dispatcher.Invoke(() => { }, System.Windows.Threading.DispatcherPriority.Render);
                }

                var imported = SettingsManager.Settings.Appearance.ImportedUIFonts ??= new List<string>();
                imported.Remove(entry);

                if (!GlobalFontHelper.RemoveImportedFont(entry, imported))
                {
                    GlobalFontHelper.RegisterPendingDelete(entry);
                    LogHelper.WriteLogToFile($"字体文件正被占用，已登记退出时删除: {entry}", LogHelper.LogType.Warning);
                    MessageBox.Show(ThemeStrings.Theme_UIFont_RemovePending, ThemeStrings.Theme_UIFontLabel,
                        MessageBoxButton.OK, MessageBoxImage.Information);
                }
                SettingsManager.SaveSettingsToFile();

                _isApplyingUIFontFromSettings = true;
                try
                {
                    LoadUIFontItems();
                    SelectComboBoxItemByTag(ComboBoxUIFont, SettingsManager.Settings.Appearance.GlobalUIFontFamily);
                }
                finally
                {
                    _isApplyingUIFontFromSettings = false;
                }
            }
            catch (Exception ex) { LogHelper.WriteLogToFile($"移除导入字体时出错: {ex.Message}", LogHelper.LogType.Error); }
        }

        #endregion
    }
}
