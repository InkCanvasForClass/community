using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using MessageBox = System.Windows.MessageBox;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;
using ContentDialogButton = Ink_Canvas.Windows.SettingsViews.Handy.ContentDialogButton;
// ManageNameRostersWindow lives in Ink_Canvas namespace

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class RandomDrawPage : SettingsPageBase
    {
        private bool _isLoaded = false;

        public RandomDrawPage()
        {
            InitializeComponent();
            Loaded += Page_Loaded;
            Unloaded += Page_Unloaded;
        }

        private void Page_Loaded(object sender, RoutedEventArgs e)
        {
            LoadSettings();
            _isLoaded = true;
            UpdateAllSliderTexts();
            SliderTouchHelper.AddTouchSupportToAllSliders(this);
        }

        private void UpdateAllSliderTexts()
        {
            UpdateSliderText(RandWindowOnceCloseLatencySlider, RandWindowOnceCloseLatencyText, "{0:F1}");
            UpdateSliderText(RandWindowOnceMaxStudentsSlider, RandWindowOnceMaxStudentsText, "{0:0}");
            UpdateSliderText(MLAvoidanceHistorySlider, MLAvoidanceHistoryText, "{0:0}");
            UpdateSliderText(MLAvoidanceWeightSlider, MLAvoidanceWeightText, "{0:F1}");
            UpdateSliderText(TimerVolumeSlider, TimerVolumeText, "{0:F1}");
            UpdateSliderText(ProgressiveReminderVolumeSlider, ProgressiveReminderVolumeText, "{0:F1}");
            UpdateQuickDrawFinalJumpProbabilityText();
            UpdateSliderText(QuickDrawFinalJumpDelaySlider, QuickDrawFinalJumpDelayText, "{0:F1}");
        }

        private void UpdateSliderText(Slider slider, TextBlock textBlock, string format)
        {
            if (slider == null || textBlock == null) return;
            textBlock.Text = string.Format(format, slider.Value);
        }

        private void Page_Unloaded(object sender, RoutedEventArgs e)
        {
            ApplyTotalStudentsSetting();
            _isLoaded = false;
        }

        private void LoadSettings()
        {
            var settings = SettingsManager.Settings;
            if (settings?.RandSettings == null) return;

            ToggleSwitchDisplayRandWindowNamesInputBtn.IsOn = settings.RandSettings.DisplayRandWindowNamesInputBtn;
            RandWindowOnceCloseLatencySlider.Value = settings.RandSettings.RandWindowOnceCloseLatency;
            RandWindowOnceMaxStudentsSlider.Value = settings.RandSettings.RandWindowOnceMaxStudents;
            ComboBoxTotalStudents.Text = settings.RandSettings.TotalStudents.ToString();
            ToggleSwitchShowRandomAndSingleDraw.IsOn = settings.RandSettings.ShowRandomAndSingleDraw;
            ToggleSwitchEnableQuickDraw.IsOn = settings.RandSettings.EnableQuickDraw;
            ToggleSwitchQuickDrawExternalCaller.IsOn = settings.RandSettings.QuickDrawExternalCaller;
            ToggleSwitchQuickDrawFinalJump.IsOn = settings.RandSettings.EnableQuickDrawFinalJump;
            QuickDrawFinalJumpProbabilitySlider.Value = settings.RandSettings.QuickDrawFinalJumpProbability * 100;
            QuickDrawFinalJumpDelaySlider.Value = settings.RandSettings.QuickDrawFinalJumpSettleDelaySeconds;
            ToggleSwitchQuickDrawFinalJumpPulse.IsOn = settings.RandSettings.EnableQuickDrawFinalJumpPulse;
            ToggleSwitchExternalCaller.IsOn = settings.RandSettings.DirectCallCiRand;
            ComboBoxExternalCallerType.SelectedIndex = settings.RandSettings.ExternalCallerType;

            ToggleSwitchUseNewRollCallUI.IsOn = settings.RandSettings.UseNewRollCallUI;
            ToggleSwitchDisplayRandWindowNamesInputBtn.Visibility = settings.RandSettings.UseNewRollCallUI ? Visibility.Collapsed : Visibility.Visible;
            ToggleSwitchEnableMLAvoidance.IsOn = settings.RandSettings.EnableMLAvoidance;
            MLAvoidanceHistorySlider.Value = settings.RandSettings.MLAvoidanceHistoryCount;
            MLAvoidanceWeightSlider.Value = settings.RandSettings.MLAvoidanceWeight;

            if (settings.RandSettings.UseLegacyTimerUI)
                ComboBoxTimerUIStyle.SelectedIndex = 0;
            else
                ComboBoxTimerUIStyle.SelectedIndex = 1;
            ToggleSwitchEnableOvertimeCountUp.IsOn = settings.RandSettings.EnableOvertimeCountUp;

            bool canEnableRedText = settings.RandSettings.EnableOvertimeCountUp && settings.RandSettings.EnableOvertimeRedText;
            ToggleSwitchEnableOvertimeRedText.IsOn = canEnableRedText;

            TimerVolumeSlider.Value = settings.RandSettings.TimerVolume;
            ToggleSwitchEnableProgressiveReminder.IsOn = settings.RandSettings.EnableProgressiveReminder;
            ProgressiveReminderVolumeSlider.Value = settings.RandSettings.ProgressiveReminderVolume;

            UpdateNameRostersInComboBox();
            UpdatePickNameBackgroundsInComboBox();
            if (settings.RandSettings.SelectedBackgroundIndex >= ComboBoxPickNameBackground.Items.Count)
            {
                settings.RandSettings.SelectedBackgroundIndex = 0;
            }
            ComboBoxPickNameBackground.SelectedIndex = settings.RandSettings.SelectedBackgroundIndex;
        }

        #region Basic Settings

        private void ToggleSwitchDisplayRandWindowNamesInputBtn_OnToggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.DisplayRandWindowNamesInputBtn = ToggleSwitchDisplayRandWindowNamesInputBtn.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void RandWindowOnceCloseLatencySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(RandWindowOnceCloseLatencySlider, RandWindowOnceCloseLatencyText, "{0:F1}");
            if (!_isLoaded) return;
            var val = Math.Round(RandWindowOnceCloseLatencySlider.Value, 2);
            RandWindowOnceCloseLatencySlider.Value = val;
            SettingsManager.Settings.RandSettings.RandWindowOnceCloseLatency = val;
            SettingsManager.SaveSettingsToFile();
        }

        private void RandWindowOnceMaxStudentsSlider_ValueChanged(object sender, RoutedEventArgs e)
        {
            UpdateSliderText(RandWindowOnceMaxStudentsSlider, RandWindowOnceMaxStudentsText, "{0:0}");
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.RandWindowOnceMaxStudents = (int)RandWindowOnceMaxStudentsSlider.Value;
            SettingsManager.SaveSettingsToFile();
        }

        private void ComboBoxTotalStudents_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (sender is ComboBox comboBox && comboBox.SelectedItem is ComboBoxItem item)
            {
                comboBox.Text = item.Content?.ToString() ?? comboBox.Text;
                ApplyTotalStudentsSetting();
            }
        }

        private void ComboBoxTotalStudents_LostFocus(object sender, RoutedEventArgs e)
        {
            ApplyTotalStudentsSetting();
        }

        private void ComboBoxTotalStudents_DropDownClosed(object sender, EventArgs e)
        {
            ApplyTotalStudentsSetting();
        }

        private void ComboBoxTotalStudents_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (!_isLoaded || sender is not ComboBox comboBox || comboBox.IsDropDownOpen) return;

            if (e.Key == Key.Enter)
            {
                ApplyTotalStudentsSetting();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && SettingsManager.Settings?.RandSettings != null)
            {
                comboBox.Text = SettingsManager.Settings.RandSettings.TotalStudents.ToString();
                e.Handled = true;
            }
        }

        private void ApplyTotalStudentsSetting()
        {
            if (!_isLoaded) return;
            var randSettings = SettingsManager.Settings?.RandSettings;
            if (randSettings == null || ComboBoxTotalStudents == null) return;

            if (!int.TryParse(ComboBoxTotalStudents.Text?.Trim(), out int totalStudents))
            {
                totalStudents = randSettings.TotalStudents;
            }
            totalStudents = RandSettings.NormalizeTotalStudents(totalStudents);

            string normalizedText = totalStudents.ToString();
            if (!string.Equals(ComboBoxTotalStudents.Text, normalizedText, StringComparison.Ordinal))
            {
                ComboBoxTotalStudents.Text = normalizedText;
            }
            if (randSettings.TotalStudents == totalStudents) return;

            randSettings.TotalStudents = totalStudents;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchShowRandomAndSingleDraw_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            bool isToggled = ToggleSwitchShowRandomAndSingleDraw.IsOn;
            SettingsManager.Settings.RandSettings.ShowRandomAndSingleDraw = isToggled;

            SettingsActionHub.OnShowRandomAndSingleDrawChanged(isToggled);

            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableQuickDraw_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.EnableQuickDraw = ToggleSwitchEnableQuickDraw.IsOn;
            SettingsManager.SaveSettingsToFile();

            SettingsActionHub.OnEnableQuickDrawChanged();
        }

        private void ToggleSwitchQuickDrawExternalCaller_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.QuickDrawExternalCaller = ToggleSwitchQuickDrawExternalCaller.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchQuickDrawFinalJump_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            // 概率滑杆的展开/收起由 LabeledSettingsCard 的 ExpandableContent 按 IsOn 自动处理
            SettingsManager.Settings.RandSettings.EnableQuickDrawFinalJump = ToggleSwitchQuickDrawFinalJump.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void QuickDrawFinalJumpProbabilitySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateQuickDrawFinalJumpProbabilityText();
            if (!_isLoaded) return;
            var slider = QuickDrawFinalJumpProbabilitySlider;
            var val = Math.Round(slider.Value);
            // 仅当四舍五入纠正了显示值时才回写；那次 set 会重入 ValueChanged 完成保存。
            if (slider.Value != val)
            {
                slider.Value = val;
                return;
            }
            SettingsManager.Settings.RandSettings.QuickDrawFinalJumpProbability = val / 100.0;
            SettingsManager.SaveSettingsToFile();
        }

        private void UpdateQuickDrawFinalJumpProbabilityText()
        {
            if (QuickDrawFinalJumpProbabilitySlider == null || QuickDrawFinalJumpProbabilityText == null) return;
            QuickDrawFinalJumpProbabilityText.Text = $"{(int)Math.Round(QuickDrawFinalJumpProbabilitySlider.Value)}%";
        }

        private void ToggleSwitchQuickDrawFinalJumpPulse_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.EnableQuickDrawFinalJumpPulse = ToggleSwitchQuickDrawFinalJumpPulse.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void QuickDrawFinalJumpDelaySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(QuickDrawFinalJumpDelaySlider, QuickDrawFinalJumpDelayText, "{0:F1}");
            if (!_isLoaded) return;
            var val = Math.Round(QuickDrawFinalJumpDelaySlider.Value, 2);
            QuickDrawFinalJumpDelaySlider.Value = val;
            SettingsManager.Settings.RandSettings.QuickDrawFinalJumpSettleDelaySeconds = val;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchExternalCaller_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.DirectCallCiRand = ToggleSwitchExternalCaller.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ComboBoxExternalCallerType_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.ExternalCallerType = ComboBoxExternalCallerType.SelectedIndex;
            SettingsManager.SaveSettingsToFile();
        }

        #endregion

        #region Name Roster Schemes

        private void UpdateNameRostersInComboBox()
        {
            if (ComboBoxNameRoster == null) return;

            bool wasLoaded = _isLoaded;
            _isLoaded = false;
            try
            {
                ComboBoxNameRoster.Items.Clear();

                var noneItem = new ComboBoxItem
                {
                    Content = RandomStrings.Random_Roster_None,
                    Tag = "",
                };
                ComboBoxNameRoster.Items.Add(noneItem);

                string selectedGuid = SettingsManager.Settings?.RandSettings?.SelectedNameRosterGuid ?? "";
                int selectedIndex = 0;
                var rosters = SettingsManager.Settings?.RandSettings?.NameRosters;
                if (rosters != null)
                {
                    for (int i = 0; i < rosters.Count; i++)
                    {
                        var roster = rosters[i];
                        var item = new ComboBoxItem
                        {
                            Content = roster.Name,
                            Tag = roster.Guid ?? "",
                        };
                        ComboBoxNameRoster.Items.Add(item);
                        if (!string.IsNullOrEmpty(selectedGuid) &&
                            string.Equals(roster.Guid, selectedGuid, StringComparison.OrdinalIgnoreCase))
                        {
                            selectedIndex = i + 1;
                        }
                    }
                }

                ComboBoxNameRoster.SelectedIndex = selectedIndex;
            }
            finally
            {
                _isLoaded = wasLoaded;
            }
        }

        private void ComboBoxNameRoster_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            if (!(ComboBoxNameRoster.SelectedItem is ComboBoxItem selectedItem)) return;

            string guid = selectedItem.Tag as string ?? "";
            if (string.IsNullOrEmpty(guid))
            {
                // 选“未选择方案”：只清空选中状态，不改 Names.txt
                if (SettingsManager.Settings?.RandSettings != null)
                {
                    SettingsManager.Settings.RandSettings.SelectedNameRosterGuid = "";
                    SettingsManager.SaveSettingsToFile();
                }
                return;
            }

            NameRosterManager.SelectAndApply(guid);
        }

        private async void ButtonAddNameRoster_Click(object sender, RoutedEventArgs e)
        {
            var owner = Window.GetWindow(this) ?? Application.Current.MainWindow;
            string guid = await ManageNameRostersWindow.AddNewRosterDialogAsync(owner);
            if (string.IsNullOrEmpty(guid)) return;

            // 新建后自动设为当前方案
            NameRosterManager.SelectAndApply(guid);
            UpdateNameRostersInComboBox();
        }

        private async void ButtonManageNameRosters_Click(object sender, RoutedEventArgs e)
        {
            var mw = Application.Current.MainWindow as MainWindow;
            if (mw == null) return;

            // 增设/重命名在控件内部用 ContentDialog 完成（同一时刻只能开一个，
            // 已打开时会就地切换内容）；此处只负责展示管理列表。
            // 覆盖默认 ContentDialogMaxWidth(548)：内容 UserControl 固定 640×360，
            // 列表在控件内部纵向滚动，避免横向裁切操作按钮。
            var content = new ManageNameRostersWindow();
            var dialog = new Ink_Canvas.Windows.SettingsViews.Handy.ContentDialog
            {
                Title = RandomStrings.Random_Roster_ManageWindowTitle,
                Content = content,
                CloseButtonText = NotificationStrings.AnimationOff,
                Owner = Window.GetWindow(this) ?? mw,
                DefaultButton = Ink_Canvas.Windows.SettingsViews.Handy.ContentDialogButton.Close,
                Resources =
                {
                    ["ContentDialogMaxWidth"] = 720d,
                    ["ContentDialogMaxHeight"] = 560d
                }
            };

            await dialog.ShowAsync();
            UpdateNameRostersInComboBox();
        }

        #endregion

        #region Background

        private void UpdatePickNameBackgroundsInComboBox()
        {
            if (ComboBoxPickNameBackground == null) return;

            while (ComboBoxPickNameBackground.Items.Count > 1)
            {
                ComboBoxPickNameBackground.Items.RemoveAt(ComboBoxPickNameBackground.Items.Count - 1);
            }

            foreach (var background in SettingsManager.Settings.RandSettings.CustomPickNameBackgrounds)
            {
                ComboBoxItem item = new ComboBoxItem();
                item.Content = background.Name;
                ComboBoxPickNameBackground.Items.Add(item);
            }
        }

        private void ComboBoxPickNameBackground_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.SelectedBackgroundIndex = ComboBoxPickNameBackground.SelectedIndex;
            SettingsManager.SaveSettingsToFile();
        }

        private async void ButtonAddCustomBackground_Click(object sender, RoutedEventArgs e)
        {
            var mw = Application.Current.MainWindow as MainWindow;
            if (mw == null) return;

            var content = new AddPickNameBackgroundWindow(mw);
            var dialog = new Ink_Canvas.Windows.SettingsViews.Handy.ContentDialog
            {
                Title = Properties.RandomStrings.Random_AddBg_WindowTitle,
                Content = content,
                PrimaryButtonText = FloatingBarStrings.Tools_Save,
                CloseButtonText = Properties.RandomStrings.Random_Cancel,
                Owner = Window.GetWindow(this) ?? mw,
                DefaultButton = Ink_Canvas.Windows.SettingsViews.Handy.ContentDialogButton.Primary
            };

            content.OnInputChanged += () =>
            {
                dialog.IsPrimaryButtonEnabled = content.CanSave();
            };
            dialog.IsPrimaryButtonEnabled = content.CanSave();

            dialog.PrimaryButtonClick += (s, args) =>
            {
                var deferral = args.GetDeferral();
                if (content.Save())
                {
                    ComboBoxPickNameBackground.SelectedIndex = ComboBoxPickNameBackground.Items.Count - 1;
                    dialog.Hide();
                }
                deferral.Complete();
            };

            await dialog.ShowAsync();
        }

        private async void ButtonManageBackgrounds_Click(object sender, RoutedEventArgs e)
        {
            var mw = Application.Current.MainWindow as MainWindow;
            if (mw == null) return;

            var content = new ManagePickNameBackgroundsWindow(mw);
            var dialog = new Ink_Canvas.Windows.SettingsViews.Handy.ContentDialog
            {
                Title = Properties.RandomStrings.Random_ManageBg_WindowTitle,
                Content = content,
                CloseButtonText = Properties.NotificationStrings.AnimationOff,
                Owner = Window.GetWindow(this) ?? mw,
                DefaultButton = Ink_Canvas.Windows.SettingsViews.Handy.ContentDialogButton.Close
            };
            await dialog.ShowAsync();
        }

        #endregion

        #region New Roll Call UI

        private void ToggleSwitchUseNewRollCallUI_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.UseNewRollCallUI = ToggleSwitchUseNewRollCallUI.IsOn;
            ToggleSwitchDisplayRandWindowNamesInputBtn.Visibility = ToggleSwitchUseNewRollCallUI.IsOn ? Visibility.Collapsed : Visibility.Visible;
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableMLAvoidance_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.EnableMLAvoidance = ToggleSwitchEnableMLAvoidance.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void MLAvoidanceHistorySlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(MLAvoidanceHistorySlider, MLAvoidanceHistoryText, "{0:0}");
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.MLAvoidanceHistoryCount = (int)MLAvoidanceHistorySlider.Value;
            SettingsManager.SaveSettingsToFile();
        }

        private void MLAvoidanceWeightSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(MLAvoidanceWeightSlider, MLAvoidanceWeightText, "{0:F1}");
            if (!_isLoaded) return;
            var slider = MLAvoidanceWeightSlider;
            var val = Math.Round(slider.Value, 2);
            // 仅当四舍五入纠正了显示值时才回写；那次 set 会重入 ValueChanged 完成保存。
            if (slider.Value != val)
            {
                slider.Value = val;
                return;
            }
            SettingsManager.Settings.RandSettings.MLAvoidanceWeight = val;
            SettingsManager.SaveSettingsToFile();
        }

        #endregion

        #region Timer

        private void ComboBoxTimerUIStyle_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (!_isLoaded) return;
            var selectedItem = ComboBoxTimerUIStyle.SelectedItem as System.Windows.Controls.ComboBoxItem;
            var tag = selectedItem?.Tag?.ToString() ?? "Default";
            SettingsManager.Settings.RandSettings.UseLegacyTimerUI = tag == "Legacy";
            SettingsManager.Settings.RandSettings.UseNewStyleUI = tag == "NewStyle";
            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableOvertimeCountUp_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.EnableOvertimeCountUp = ToggleSwitchEnableOvertimeCountUp.IsOn;

            if (!ToggleSwitchEnableOvertimeCountUp.IsOn)
            {
                ToggleSwitchEnableOvertimeRedText.IsOn = false;
                SettingsManager.Settings.RandSettings.EnableOvertimeRedText = false;
            }

            SettingsManager.SaveSettingsToFile();
        }

        private void ToggleSwitchEnableOvertimeRedText_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;

            if (ToggleSwitchEnableOvertimeRedText.IsOn && !ToggleSwitchEnableOvertimeCountUp.IsOn)
            {
                ToggleSwitchEnableOvertimeCountUp.IsOn = true;
                SettingsManager.Settings.RandSettings.EnableOvertimeCountUp = true;
            }

            SettingsManager.Settings.RandSettings.EnableOvertimeRedText = ToggleSwitchEnableOvertimeRedText.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void TimerVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(TimerVolumeSlider, TimerVolumeText, "{0:F1}");
            if (!_isLoaded) return;
            var slider = TimerVolumeSlider;
            var val = Math.Round(slider.Value, 2);
            if (slider.Value != val)
            {
                slider.Value = val;
                return;
            }
            SettingsManager.Settings.RandSettings.TimerVolume = val;
            SettingsManager.SaveSettingsToFile();
        }

        private void ButtonSelectCustomTimerSound_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = RandomStrings.Random_SelectTimerAlarm,
                Filter = RandomStrings.Random_AudioFilter,
                DefaultExt = "wav"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                SettingsManager.Settings.RandSettings.CustomTimerSoundPath = openFileDialog.FileName;
                SettingsManager.SaveSettingsToFile();
                MessageBoxHelper.Show(this, RandomStrings.Random_CustomAlarmSuccess, RandomStrings.Random_AlarmSetupSuccess, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void ButtonResetTimerSound_Click(object sender, RoutedEventArgs e)
        {
            SettingsManager.Settings.RandSettings.CustomTimerSoundPath = "";
            SettingsManager.SaveSettingsToFile();
            MessageBoxHelper.Show(this, RandomStrings.Random_ResetAlarmSuccess, RandomStrings.Random_ResetSuccess, MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void ToggleSwitchEnableProgressiveReminder_Toggled(object sender, RoutedEventArgs e)
        {
            if (!_isLoaded) return;
            SettingsManager.Settings.RandSettings.EnableProgressiveReminder = ToggleSwitchEnableProgressiveReminder.IsOn;
            SettingsManager.SaveSettingsToFile();
        }

        private void ProgressiveReminderVolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            UpdateSliderText(ProgressiveReminderVolumeSlider, ProgressiveReminderVolumeText, "{0:F1}");
            if (!_isLoaded) return;
            var slider = ProgressiveReminderVolumeSlider;
            var val = Math.Round(slider.Value, 2);
            if (slider.Value != val)
            {
                slider.Value = val;
                return;
            }
            SettingsManager.Settings.RandSettings.ProgressiveReminderVolume = val;
            SettingsManager.SaveSettingsToFile();
        }

        private void ButtonSelectCustomProgressiveReminderSound_Click(object sender, RoutedEventArgs e)
        {
            Microsoft.Win32.OpenFileDialog openFileDialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = RandomStrings.Random_SelectProgressiveAlarm,
                Filter = RandomStrings.Random_AudioFilter,
                DefaultExt = "wav"
            };

            if (openFileDialog.ShowDialog() == true)
            {
                SettingsManager.Settings.RandSettings.ProgressiveReminderSoundPath = openFileDialog.FileName;
                SettingsManager.SaveSettingsToFile();
            }
        }

        private void ButtonResetProgressiveReminderSound_Click(object sender, RoutedEventArgs e)
        {
            SettingsManager.Settings.RandSettings.ProgressiveReminderSoundPath = "";
            SettingsManager.SaveSettingsToFile();
        }

        #endregion
    }
}
