using Ink_Canvas.Helpers;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OSVersionExtension;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using File = System.IO.File;
using OperatingSystem = OSVersionExtension.OperatingSystem;
using WinForms = System.Windows.Forms;

namespace Ink_Canvas
{
    public partial class MainWindow : Ink_Canvas.Helpers.PerformanceTransparentWin
    {
        /// <summary>
        /// 从配置文件加载用户设置并将其应用到主窗口和相关控件的状态（包括启动、外观、画布、手势、PPT、自动化等各项配置）。
        /// </summary>
        /// <param name="isStartup">指示当前为应用启动阶段；为 true 时按启动流程应用启动相关设置（例如触发启动专用动作和启动时的行为）。</param>
        /// <summary>
        /// 从当前配置文件重新加载设置并应用到界面（热重载），不触发启动逻辑与自动更新检查。
        /// 用于配置文件切换后立即生效。
        /// </summary>
        public void ReloadSettingsFromFile()
        {
            LoadSettings(false, skipAutoUpdateCheck: true);
            SyncWhiteboardTipsAutoHide();
        }

        /// <summary>
        /// 重置为默认设置并记录失败原因。仅在 <see cref="Settings"/> 仍为 null 或加载链路完全失败时调用。
        /// </summary>
        /// <param name="reason">失败原因描述，会以 Warning 级别写入日志。</param>
        private void FallbackToDefaultSettings(string reason)
        {
            LogHelper.WriteLogToFile(reason, LogHelper.LogType.Warning);
            BtnResetToSuggestion_Click(null, null);
        }

        /// <param name="skipAutoUpdateCheck">指示是否跳过自动更新检查；为 true 时不会在加载设置后执行自动更新检测。</param>
        private void LoadSettings(bool isStartup = false, bool skipAutoUpdateCheck = false)
        {
            try
            {
                string settingsFilePath = System.IO.Path.Combine(App.RootPath, settingsFileName);
                if (File.Exists(settingsFilePath))
                {
                    try
                    {
                        string text = App.CachedSettingsJson ?? File.ReadAllText(settingsFilePath);
                        Settings = JsonConvert.DeserializeObject<Settings>(text);

                        if (Settings != null)
                        {
                            LogHelper.SetLogLevel(Settings?.Advanced?.LogLevel);
                            CleanupObsoleteSettings(text);
                        }

                        // 验证设置是否成功加载
                        if (Settings == null)
                        {
                            LogHelper.WriteLogToFile("配置文件解析失败，尝试从备份恢复", LogHelper.LogType.Warning);
                            if (AutoBackupManager.TryRestoreFromBackup())
                            {
                                // 重新尝试加载
                                text = File.ReadAllText(settingsFilePath);
                                Settings = JsonConvert.DeserializeObject<Settings>(text);
                                if (Settings != null)
                                {
                                    // 清理过期配置项
                                    CleanupObsoleteSettings(text);
                                }
                            }

                            // 如果仍然失败，使用默认设置
                            if (Settings == null)
                            {
                                FallbackToDefaultSettings("从备份恢复失败，使用默认设置");
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"配置文件加载失败: {ex.Message}", LogHelper.LogType.Error);

                        // 尝试从备份恢复
                        LogHelper.WriteLogToFile("尝试从备份恢复配置文件", LogHelper.LogType.Warning);
                        if (AutoBackupManager.TryRestoreFromBackup())
                        {
                            try
                            {
                                string text = File.ReadAllText(settingsFilePath);
                                Settings = JsonConvert.DeserializeObject<Settings>(text);
                                if (Settings != null)
                                {
                                    // 清理过期配置项
                                    CleanupObsoleteSettings(text);
                                }
                            }
                            catch (Exception restoreEx)
                            {
                                LogHelper.WriteLogToFile($"从备份恢复后重新加载失败: {restoreEx.Message}", LogHelper.LogType.Error);
                                FallbackToDefaultSettings("从备份恢复后重新加载失败，使用默认设置");
                            }
                        }

                        // 如果仍然失败，使用默认设置
                        if (Settings == null)
                        {
                            FallbackToDefaultSettings("从备份恢复失败，使用默认设置");
                        }
                    }
                }
                else
                {
                    LogHelper.WriteLogToFile("配置文件不存在，尝试从备份恢复", LogHelper.LogType.Warning);
                    if (AutoBackupManager.TryRestoreFromBackup())
                    {
                        try
                        {
                            string text = File.ReadAllText(settingsFilePath);
                            Settings = JsonConvert.DeserializeObject<Settings>(text);
                            if (Settings != null)
                            {
                                // 清理过期配置项
                                CleanupObsoleteSettings(text);
                            }
                        }
                        catch (Exception restoreEx)
                        {
                            LogHelper.WriteLogToFile($"从备份恢复后加载失败: {restoreEx.Message}", LogHelper.LogType.Error);
                            FallbackToDefaultSettings("从备份恢复后加载失败，使用默认设置");
                        }
                    }

                    // 如果仍然失败，使用默认设置
                    if (Settings == null)
                    {
                        FallbackToDefaultSettings("从备份恢复失败，使用默认设置");
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(ex.ToString(), LogHelper.LogType.Error);
            }

            if (SettingsManager.MigrateAvoidFullScreenPolicyDerivedState() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Window] 迁移避免画布全屏策略后保存失败", LogHelper.LogType.Warning);
            }

            // Migrate legacy chicken soup source setting to new multi-source format
            if (SettingsManager.MigrateChickenSoupSettings() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[ChickenSoup] 迁移名言设置后保存失败", LogHelper.LogType.Warning);
            }
            SettingsManager.MigrateVideoBoothSettings();

            if (SettingsManager.MigrateAutoStartSetting() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[AutoStart] 迁移后的开机自启设置保存失败", LogHelper.LogType.Warning);
            }

            if (SettingsManager.MigrateUpdatePackageDefaults() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Update] 迁移更新包默认设置后保存失败", LogHelper.LogType.Warning);
            }

            if (SettingsManager.MigrateInkPerformanceDefaults() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Ink] 迁移墨迹性能推荐档（多线程/平滑/预测/WindowChrome/RawInput）后保存失败", LogHelper.LogType.Warning);
            }

            if (SettingsManager.MigrateCursorSettings() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Cursor] 迁移鼠标光标/手写笔圆点设置后保存失败", LogHelper.LogType.Warning);
            }

            if (SettingsManager.MigrateToolbarOriginalIconDefault() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Toolbar] 迁移默认原版图标设置后保存失败", LogHelper.LogType.Warning);
            }

            if (SettingsManager.MigrateBrushTipSettings() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Ink] 迁移分设备笔锋/压感设置后保存失败", LogHelper.LogType.Warning);
            }

            if (isStartup && !AutoStartHelper.TryReconcile(Settings.Startup.RunAtStartup))
            {
                LogHelper.WriteLogToFile("[AutoStart] 启动时校验或修复开机自启快捷方式失败", LogHelper.LogType.Warning);
            }
            if (SettingsManager.MigrateExitFoldModeSettings() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[Fold] 迁移退出白板/PPT 后的浮动栏形态设置失败", LogHelper.LogType.Warning);
            }

            if (SettingsManager.MigrateUInkDefaultSaveFormat() && !SettingsManager.TrySaveSettingsToFile())
            {
                LogHelper.WriteLogToFile("[UInk] 迁移默认墨迹保存格式后保存失败", LogHelper.LogType.Warning);
            }

            SettingsManager.MigrateAutoStartSetting();

            if (isStartup && !AutoStartHelper.TryReconcile(Settings.Startup.RunAtStartup))
            {
                LogHelper.WriteLogToFile("[AutoStart] 启动时校验或修复开机自启快捷方式失败", LogHelper.LogType.Warning);
            }

            try
            {
                if (Settings?.Appearance != null)
                {
                    var preferredLanguage = Settings.Appearance.Language ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(preferredLanguage))
                    {
                        LocalizationHelper.TrySetCulture(preferredLanguage);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"从配置应用界面语言失败: {ex.Message}", LogHelper.LogType.Error);
            }

            try
            {
                GlobalFontHelper.Apply(Settings?.Appearance?.GlobalUIFontFamily);
                GlobalFontHelper.CleanupOrphanedFonts(Settings?.Appearance?.ImportedUIFonts);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"从配置应用界面字体失败: {ex.Message}", LogHelper.LogType.Error);
            }

            try
            {
                ProcessProtectionManager.ApplyFromSettings();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[ProcGuard] 按设置应用进程保护失败: {ex.Message}", LogHelper.LogType.Info);
            }

            // Startup
            if (isStartup)
            {
                try
                {
                    CursorIcon_Click(null, null);
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile($"启动时切换光标模式失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }

            if (Settings.Startup != null)
            {
                if (isStartup)
                {
                    if (Settings.Automation.AutoDelSavedFiles)
                    {
                        DelAutoSavedFiles.DeleteFilesOlder(Settings.Automation.AutoSavedStrokesLocation,
                            Settings.Automation.AutoDelSavedFilesDaysThreshold);
                    }
                }

                if (Settings.Startup.IsEnableNibMode)
                {
                    ToggleSwitchEnableNibMode.IsOn = true;
                    BoardToggleSwitchEnableNibMode.IsOn = true;
                    BoundsWidth = Settings.Advanced.NibModeBoundsWidth;
                }
                else
                {
                    ToggleSwitchEnableNibMode.IsOn = false;
                    BoardToggleSwitchEnableNibMode.IsOn = false;
                    BoundsWidth = Settings.Advanced.FingerModeBoundsWidth;
                }

                // 设置自动更新相关选项
                if ((Settings.Startup.IsAutoUpdate ||
                     AutoUpdateHelper.CurrentBuildUsesPolicyControlledUpdates()) &&
                    !skipAutoUpdateCheck)
                {
                    if (isStartup)
                    {
                        _pendingStartupAutoUpdateCheck = true;
                    }
                    else
                    {
                        LogHelper.WriteLogToFile("AutoUpdate | Running auto-update check after settings change");
                        AutoUpdate();
                    }
                }
            }
            else
            {
                Settings.Startup = new Startup();
                Settings.Startup.IsEnableNibMode = false;
                ToggleSwitchEnableNibMode.IsOn = false;
                BoardToggleSwitchEnableNibMode.IsOn = false;
                BoundsWidth = Settings.Advanced.FingerModeBoundsWidth;
            }

            if (Settings.Startup.CrashAction == 0)
            {
                App.CrashAction = App.CrashActionType.SilentRestart;
            }
            else
            {
                App.CrashAction = App.CrashActionType.NoAction;
            }

            // Appearance - UI initialization (settings loading moved to AppearancePage)
            try
            {
                if (Settings.Appearance != null)
                {
                    if (Settings.Appearance.ViewboxFloatingBarScaleTransformValue != 0)
                    {
                        double userVal = Settings.Appearance.ViewboxFloatingBarScaleTransformValue;
                        // 限制用户设置值在有效范围内
                        double clampedUserVal = (userVal > 0.5 && userVal < 1.25) ? userVal :
                                                   userVal <= 0.5 ? 0.5 :
                                                   userVal >= 1.25 ? 1.25 : 1.0;

                        double actualScale = clampedUserVal;

                        // 最终范围限制：0.5x ~ 1.25x
                        ViewboxFloatingBarScaleTransform.ScaleX = actualScale;
                        ViewboxFloatingBarScaleTransform.ScaleY = actualScale;
                    }

                    ViewboxFloatingBar.Opacity = Settings.Appearance.ViewboxFloatingBarOpacityValue;

                    ViewboxBlackboardCenterSideScaleTransform.ScaleX = Settings.Appearance.ViewboxBlackBoardScaleTransformValue;
                    ViewboxBlackboardCenterSideScaleTransform.ScaleY = Settings.Appearance.ViewboxBlackBoardScaleTransformValue;

                    ViewboxBlackboardLeftSideScaleTransform.ScaleX = Settings.Appearance.ViewboxBlackBoardLeftScaleTransformValue;
                    ViewboxBlackboardLeftSideScaleTransform.ScaleY = Settings.Appearance.ViewboxBlackBoardLeftScaleTransformValue;
                    ViewboxBlackboardRightSideScaleTransform.ScaleX = Settings.Appearance.ViewboxBlackBoardRightScaleTransformValue;
                    ViewboxBlackboardRightSideScaleTransform.ScaleY = Settings.Appearance.ViewboxBlackBoardRightScaleTransformValue;

                    ViewboxBlackboardLeftSide.Opacity = Settings.Appearance.BoardToolbarLeftOpacity;
                    ViewboxBlackboardCenterSide.Opacity = Settings.Appearance.BoardToolbarCenterOpacity;
                    ViewboxBlackboardRightSide.Opacity = Settings.Appearance.BoardToolbarRightOpacity;

                    ApplyFloatingBarMenuOpacity();
                    ApplyBoardMenuOpacity();

                    ApplyQuickPanelBottomOffset(Settings.Appearance.QuickPanelBottomOffset);
                    ApplyQuickPanelOpacity(Settings.Appearance.QuickPanelOpacity);
                    ApplySidePanelSettings();

                    // 在 ApplySidePanelSettings 之后设置图标变换，防止被 UpdateLayoutState 覆盖
                    switch (Settings.Appearance.UnFoldButtonImageType)
                    {
                        case 0:
                            RightUnFoldBtnImgChevron.Source =
                                new BitmapImage(new Uri("pack://application:,,,/Resources/new-icons/unfold-chevron.png"));
                            RightUnFoldBtnImgChevron.Width = 14;
                            RightUnFoldBtnImgChevron.Height = 14;
                            RightUnFoldBtnImgChevron.RenderTransform = new RotateTransform(180);
                            RightUnFoldBtnImgChevron.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                            LeftUnFoldBtnImgChevron.Source =
                                new BitmapImage(new Uri("pack://application:,,,/Resources/new-icons/unfold-chevron.png"));
                            LeftUnFoldBtnImgChevron.Width = 14;
                            LeftUnFoldBtnImgChevron.Height = 14;
                            LeftUnFoldBtnImgChevron.RenderTransform = null;
                            break;
                        case 1:
                            LeftUnFoldBtnImgChevron.Source =
                                new BitmapImage(new Uri("pack://application:,,,/Resources/new-icons/pen-white.png"));
                            LeftUnFoldBtnImgChevron.Width = 18;
                            LeftUnFoldBtnImgChevron.Height = 18;
                            LeftUnFoldBtnImgChevron.RenderTransformOrigin = new System.Windows.Point(0.5, 0.5);
                            LeftUnFoldBtnImgChevron.RenderTransform = new ScaleTransform(-1, 1);
                            RightUnFoldBtnImgChevron.Source =
                                new BitmapImage(new Uri("pack://application:,,,/Resources/new-icons/pen-white.png"));
                            RightUnFoldBtnImgChevron.Width = 18;
                            RightUnFoldBtnImgChevron.Height = 18;
                            RightUnFoldBtnImgChevron.RenderTransform = null;
                            break;
                    }

                    if (Settings.Appearance.FloatingBarImg >= 12 + Settings.Appearance.CustomFloatingBarImgs.Count)
                    {
                        Settings.Appearance.FloatingBarImg = 0;
                    }

                    UpdateFloatingBarIcon();
                    UpdateFloatingBarButtonsVisibility();
                    UpdateFloatingBarIcons();

                    var _taskbar = Application.Current.Resources["TaskbarTrayIcon"];
                    if (_taskbar is FrameworkElement fe)
                        fe.Visibility = Settings.Appearance.EnableTrayIcon ? Visibility.Visible : Visibility.Collapsed;

                    // 设置加载完成后主动触发一次主题刷新检查；参数传 null 表示非系统广播，不做类别过滤
                    SystemEvents_UserPreferenceChanged(null, null);
                }
                else
                {
                    Settings.Appearance = new Appearance();
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"加载外观设置失败: {ex.Message}", LogHelper.LogType.Error);
            }

            // PowerPointSettings
            if (Settings.PowerPointSettings != null)
            {
                if (Settings.PowerPointSettings.PowerPointSupport)
                {
                    // PPT监控将在Window_Loaded中启动
                }
            }
            else
            {
                Settings.PowerPointSettings = new PowerPointSettings();
            }

            // Gesture
            if (Settings.Gesture == null)
            {
                Settings.Gesture = new Gesture();
            }

            try
            {
                if (FloatingBarGesturePopupContent != null)
                {
                    FloatingBarGesturePopupContent.MultiTouchToggle.IsOn = Settings.Gesture.IsEnableMultiTouchMode;
                    FloatingBarGesturePopupContent.TwoFingerTranslateToggle.IsOn = Settings.Gesture.IsEnableTwoFingerTranslate;
                    FloatingBarGesturePopupContent.TwoFingerZoomToggle.IsOn = Settings.Gesture.IsEnableTwoFingerZoom;
                    FloatingBarGesturePopupContent.TwoFingerRotationToggle.IsOn = Settings.Gesture.IsEnableTwoFingerRotation;
                }

                if (BoardGesturePopupContent != null)
                {
                    BoardGesturePopupContent.MultiTouchToggle.IsOn = Settings.Gesture.IsEnableMultiTouchModeBoard;
                    BoardGesturePopupContent.TwoFingerTranslateToggle.IsOn = Settings.Gesture.IsEnableTwoFingerTranslateBoard;
                    BoardGesturePopupContent.TwoFingerZoomToggle.IsOn = Settings.Gesture.IsEnableTwoFingerZoomBoard;
                    BoardGesturePopupContent.TwoFingerRotationToggle.IsOn = Settings.Gesture.IsEnableTwoFingerRotationBoard;
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"同步手势开关状态失败: {ex.Message}", LogHelper.LogType.Error);
            }

            // 注意：快捷调色盘的可见性现在完全由工具栏规则集管理，不需要手动设置
            // 所有对 QuickColorPalette.Visibility 的直接操作已移除以避免冲突

            // Canvas
            if (Settings.Canvas != null)
            {
                drawingAttributes.Height = Settings.Canvas.InkWidth;
                drawingAttributes.Width = Settings.Canvas.InkWidth;

                PenWidthSlider.Value = Settings.Canvas.InkWidth * 2;
                PenAlphaSlider.Value = Settings.Canvas.InkAlpha;
                BoardPenWidthSlider.Value = Settings.Canvas.InkWidth * 2;
                BoardPenAlphaSlider.Value = Settings.Canvas.InkAlpha;

                int alpha = (int)Settings.Canvas.InkAlpha;
                if (alpha < 0) alpha = 0; if (alpha > 255) alpha = 255;
                var inkColor = drawingAttributes.Color;
                drawingAttributes.Color = Color.FromArgb((byte)alpha, inkColor.R, inkColor.G, inkColor.B);
                inkCanvas.DefaultDrawingAttributes.Color = drawingAttributes.Color;



                if (Settings.Canvas.UsingWhiteboard)
                {
                    ApplyBackgroundPresentation(Color.FromRgb(234, 235, 237),
                        NormalizeBackgroundPattern(Settings.Canvas.CustomBackgroundPattern));
                    UpdateWatermarkForegroundByBackground();
                    isUselightThemeColor = false;
                }
                else
                {
                    ApplyBackgroundPresentation(Color.FromRgb(22, 41, 36),
                        NormalizeBackgroundPattern(Settings.Canvas.CustomBackgroundPattern));
                    UpdateWatermarkForegroundByBackground();
                    isUselightThemeColor = true;
                }

                SetCursorBasedOnEditingMode(inkCanvas);


                bool allFixed = Settings.Canvas.DisablePressure
                    || (Settings.Canvas.PointerBrushTipMode == 1 && Settings.Canvas.PenPressureWidthMode == 2);
                inkCanvas.DefaultDrawingAttributes.IgnorePressure = allFixed;

                if (Settings.Canvas.EnableVelocityBrushTip)
                {
                    Settings.Canvas.InkStyle = 3;
                    Settings.Canvas.PointerBrushTipMode = 0;
                    Settings.Canvas.EnableVelocityBrushTip = false;
                }

                SyncPenStyleToggleUi();

                ComboBoxEraserSizeFloatingBar.SelectedIndex = Settings.Canvas.EraserSize;
                BoardComboBoxEraserSize.SelectedIndex = Settings.Canvas.EraserSize;


                switch (Settings.Canvas.EraserShapeType)
                {
                    case 0:
                        {
                            double k = 1;
                            switch (Settings.Canvas.EraserSize)
                            {
                                case 0:
                                    k = 0.5;
                                    break;
                                case 1:
                                    k = 0.8;
                                    break;
                                case 3:
                                    k = 1.25;
                                    break;
                                case 4:
                                    k = 1.5;
                                    break;
                            }

                            inkCanvas.EraserShape = new EllipseStylusShape(k * 90, k * 90);
                            inkCanvas.EditingMode = InkCanvasEditingMode.None;
                            break;
                        }
                    case 1:
                        {
                            double k = 1;
                            switch (Settings.Canvas.EraserSize)
                            {
                                case 0:
                                    k = 0.7;
                                    break;
                                case 1:
                                    k = 0.9;
                                    break;
                                case 3:
                                    k = 1.2;
                                    break;
                                case 4:
                                    k = 1.5;
                                    break;
                            }

                            inkCanvas.EraserShape = new RectangleStylusShape(k * 90 * 0.6, k * 90);
                            inkCanvas.EditingMode = InkCanvasEditingMode.None;
                            break;
                        }
                }

                CheckEraserTypeTab();


                // 平滑统一由 raw 实时模型器负责；WPF 自带 FitToCurve 固定关闭。
                drawingAttributes.FitToCurve = false;

                // 初始化直线自动拉直相关设置
                // 直线拉直灵敏度也在这里初始化，即使它存储在InkToShape中
                // 初始化高精度直线拉直设置

                // 初始化直线端点吸附相关设置
            }
            else
            {
                Settings.Canvas = new Canvas();
            }

            // Advanced - UI initialization (settings loading moved to AdvancedPage)
            if (Settings.Advanced != null)
            {
                // 启动时先撤销旧版本留下的全屏标记；真正覆盖整屏时由 AvoidFullScreenHelper 重新标记。
                FullScreenHelper.MarkFullscreenWindowTaskbarList(new WindowInteropHelper(this).Handle, false);
                if (IsAvoidFullScreenEnabled)
                {
                    AvoidFullScreenHelper.StartAvoidFullScreen(this);
                    AvoidFullScreenHelper.ApplyIdleBounds(this);
                }
                if (Settings.Advanced.IsEnableEdgeGestureUtil)
                {
                    if (OSVersion.GetOperatingSystem() >= OperatingSystem.Windows10)
                        EdgeGestureUtil.DisableEdgeGestures(new WindowInteropHelper(this).Handle, true);
                }
            }
            else
            {
                Settings.Advanced = new Advanced();
            }

            // InkToShape
            if (Settings.InkToShape != null)
            {
                FloatingBarToggleSwitchEnableInkToShape.IsOn = Settings.InkToShape.IsInkToShapeEnabled;
                BoardToggleSwitchEnableInkToShape.IsOn = Settings.InkToShape.IsInkToShapeEnabled;
            }
            else
            {
                Settings.InkToShape = new InkToShape();
            }

            // RandSettings - UI initialization (settings loading moved to RandomDrawPage)
            if (Settings.RandSettings != null)
            {
                if (BoardRandomDrawToolBtn != null)
                    BoardRandomDrawToolBtn.Visibility = Settings.RandSettings.ShowRandomAndSingleDraw ? Visibility.Visible : Visibility.Collapsed;
                if (BoardSingleDrawToolBtn != null)
                    BoardSingleDrawToolBtn.Visibility = Settings.RandSettings.ShowRandomAndSingleDraw ? Visibility.Visible : Visibility.Collapsed;
            }
            else
            {
                Settings.RandSettings = new RandSettings();
            }

            // ModeSettings
            if (Settings.ModeSettings == null)
            {
                Settings.ModeSettings = new ModeSettings();
            }

            if (isStartup && Settings.ModeSettings.IsPPTOnlyMode)
            {
                Hide();
                LogHelper.WriteLogToFile("启动时检测到仅PPT模式，主窗口已隐藏", LogHelper.LogType.Event);
            }

            // Automation
            if (Settings.Automation != null)
            {
                StartOrStoptimerCheckAutoFold();

                if (Settings.Automation.IsAutoKillEasiNote || Settings.Automation.IsAutoKillPPTService ||
                    Settings.Automation.IsAutoKillHiteAnnotation || Settings.Automation.IsAutoKillInkCanvas
                    || Settings.Automation.IsAutoKillICA || Settings.Automation.IsAutoKillIDT ||
                    Settings.Automation.IsAutoKillVComYouJiao
                    || Settings.Automation.IsAutoKillSeewoLauncher2DesktopAnnotation)
                {
                    timerKillProcess.Start();
                }
                else
                {
                    timerKillProcess.Stop();
                }
            }
            else
            {
                Settings.Automation = new Automation();
            }

            RefreshFloatingBarScreenFollowState();

            Dispatcher.BeginInvoke(new Action(() =>
            {
                // 折叠态下保持折叠位置，不执行展开居中：
                // 本回调在 ApplicationIdle 优先级执行，晚于启动折叠，
                // 无保护时会把工具栏拉回屏幕内（折叠标志仍为 true，用户看到"自动收纳失效"）。
                ApplyFloatingBarPlacementForCurrentMode();
            }), System.Windows.Threading.DispatcherPriority.ApplicationIdle);

            Dispatcher.BeginInvoke(new Action(() =>
            {
                UpdateQuickColorPaletteIndicator(inkCanvas.DefaultDrawingAttributes.Color);
            }), System.Windows.Threading.DispatcherPriority.Loaded);

            LogHelper.WriteLogToFile(
                $"[Settings] 设置加载完成: isStartup={isStartup}, theme={Settings.Appearance?.Theme}, language={Settings.Appearance?.Language}, pptLink={Settings.PowerPointSettings?.PPTLinkMode}",
                LogHelper.LogType.Info);
        }

        /// <summary>
        /// 将画笔自动恢复相关的设置应用到界面控件并在启用时初始化自动恢复定时器。
        /// </summary>
        /// <remarks>
        /// 会将 Settings.Canvas 中的 BrushAutoRestore 配置同步到对应的切换开关、时间文本框、颜色下拉框、宽度和透明度滑块；当颜色缺失时会使用默认值 `#FFFF0000`，当宽度无效时使用默认值 `5`。若功能被启用，会初始化并启动定时器以执行自动恢复任务。方法执行过程中会记录加载结果或错误信息到日志。
        /// </remarks>
        private void LoadBrushAutoRestoreSettings()
        {
            try
            {
                // 如果功能已启用，初始化并启动定时器
                if (Settings.Canvas.EnableBrushAutoRestore)
                {
                    InitBrushAutoRestoreTimer();
                    ScheduleBrushAutoRestore();
                }

                LogHelper.WriteLogToFile("画笔自动恢复设置已加载", LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"加载画笔自动恢复设置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 加载墨迹渐隐设置
        /// </summary>
        private void LoadInkFadeSettings()
        {
            try
            {
                if (_inkFadeManager != null)
                {
                    _inkFadeManager.IsEnabled = penType == 2 && Settings.Canvas.EnableInkFade;
                    _inkFadeManager.UpdateFadeTime(Settings.Canvas.InkFadeTime);
                    _inkFadeManager.UpdateFadeSpeedMultiplier(Settings.Canvas.InkFadeSpeedMultiplier);
                }

                _isUpdatingSliders = true;
                if (LaserPenFadeTimeSlider != null)
                    LaserPenFadeTimeSlider.Value = Math.Max(1, Math.Min(15, Settings.Canvas.InkFadeTime / 1000));
                if (BoardLaserPenFadeTimeSlider != null)
                    BoardLaserPenFadeTimeSlider.Value = Math.Max(1, Math.Min(15, Settings.Canvas.InkFadeTime / 1000));
                if (LaserPenFadeSpeedSlider != null)
                    LaserPenFadeSpeedSlider.Value = Math.Max(0.1, Math.Min(5, Settings.Canvas.InkFadeSpeedMultiplier));
                if (BoardLaserPenFadeSpeedSlider != null)
                    BoardLaserPenFadeSpeedSlider.Value = Math.Max(0.1, Math.Min(5, Settings.Canvas.InkFadeSpeedMultiplier));
                _isUpdatingSliders = false;

                // 初始化滑块文本
                UpdateSliderText(PenWidthSlider, PenWidthText, "{0:0.0}");
                UpdateSliderText(BoardPenWidthSlider, BoardPenWidthText, "{0:0.0}");
                UpdateSliderText(PenAlphaSlider, PenAlphaText, "{0:0}");
                UpdateSliderText(BoardPenAlphaSlider, BoardPenAlphaText, "{0:0}");
                UpdateSliderText(LaserPenFadeTimeSlider, LaserPenFadeTimeText, "{0:0}s");
                UpdateSliderText(BoardLaserPenFadeTimeSlider, BoardLaserPenFadeTimeText, "{0:0}s");
                UpdateSliderText(LaserPenFadeSpeedSlider, LaserPenFadeSpeedText, "{0:0.0}x");
                UpdateSliderText(BoardLaserPenFadeSpeedSlider, BoardLaserPenFadeSpeedText, "{0:0.0}x");
                if (HighlighterOverlapToggle != null)
                    HighlighterOverlapToggle.IsOn = Settings.Canvas.HighlighterOverlapEnabled;
                if (BoardHighlighterOverlapToggle != null)
                    BoardHighlighterOverlapToggle.IsOn = Settings.Canvas.HighlighterOverlapEnabled;

                LogHelper.WriteLogToFile("墨迹渐隐设置已加载", LogHelper.LogType.Trace);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"加载墨迹渐隐设置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 清理配置文件中的过期设置
        /// </summary>
        /// <param name="userConfigJson">用户配置的JSON字符串</param>
        /// <remarks>
        /// 清理过期设置时：
        /// 1. 创建默认配置对象
        /// 2. 将默认配置和用户配置都序列化为JObject
        /// 3. 递归比较并删除用户配置中多余的键
        /// 4. 如果有清理操作，重新反序列化并保存
        /// 5. 记录清理结果到日志
        /// </remarks>
        private void CleanupObsoleteSettings(string userConfigJson)
        {
            try
            {
                // 创建默认配置对象
                Settings defaultSettings = new Settings();

                // 将默认配置和用户配置都序列化为JObject
                JObject defaultConfigObj = JObject.FromObject(defaultSettings); EnsureDefaultConfigSchemaIncludesIgnoredNullKeys(defaultConfigObj);
                JObject userConfigObj = JObject.Parse(userConfigJson);

                // 记录是否有清理或迁移操作
                bool hasChanges = false;
                MigrateLegacyStartupMode(userConfigObj, ref hasChanges);
                MigrateLegacyAvoidFullScreenPolicy(userConfigObj, ref hasChanges);

                // 递归比较并删除用户配置中多余的键
                RemoveObsoleteProperties(userConfigObj, defaultConfigObj, ref hasChanges);

                // 如果有清理操作，重新反序列化并保存
                if (hasChanges)
                {
                    string cleanedJson = userConfigObj.ToString(Formatting.Indented);
                    var previousSettings = Settings;
                    Settings = JsonConvert.DeserializeObject<Settings>(cleanedJson);
                    if (SettingsManager.TrySaveSettingsToFile())
                    {
                        App.UpdateCachedSettingsJson(cleanedJson);
                        LogHelper.WriteLogToFile("已清理过期配置项", LogHelper.LogType.Event);
                    }
                    else
                    {
                        // 写盘失败时回退清理结果，避免内存/启动缓存与磁盘配置分叉，
                        // 否则后续重载会再次触发同样的替换失败而持续无法保存。
                        Settings = previousSettings;
                        LogHelper.WriteLogToFile(
                            $"清理过期配置项未写入磁盘，已回退为原配置: {SettingsManager.LastSaveError}",
                            LogHelper.LogType.Warning);
                    }
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"清理过期配置时出错: {ex.Message}", LogHelper.LogType.Error);
            }
        }

        /// <summary>
        /// 递归删除用户配置中多余的属性
        /// </summary>
        /// <param name="userObj">用户配置的JObject</param>
        /// <param name="defaultObj">默认配置的JObject</param>
        /// <param name="hasChanges">是否有变更的引用标志</param>
        /// <remarks>
        /// 递归删除多余属性时：
        /// 1. 检查用户配置和默认配置是否为空
        /// 2. 获取需要删除的键列表
        /// 3. 遍历用户配置的所有属性
        /// 4. 如果默认配置中不存在该属性，标记为删除
        /// 5. 如果两个属性都是对象类型，递归比较
        /// 6. 处理数组中的对象（如自定义图标列表等）
        /// 7. 删除标记的键
        /// 8. 设置变更标志
        /// </remarks>
        private static void MigrateLegacyStartupMode(JObject userConfigObj, ref bool hasChanges)
        {
            if (!(userConfigObj?["startup"] is JObject startup)) return;

            if (startup["startupMode"] == null && startup["enableFastStartup"]?.Type == JTokenType.Boolean)
            {
                startup["startupMode"] = startup["enableFastStartup"].Value<bool>()
                    ? (int)StartupMode.Fastest
                    : (int)StartupMode.Faster;
                hasChanges = true;
            }

            if (startup.Remove("enableFastStartup"))
            {
                hasChanges = true;
            }
        }

        private static void MigrateLegacyAvoidFullScreenPolicy(JObject userConfigObj, ref bool hasChanges)
        {
            if (!(userConfigObj?["advanced"] is JObject advanced)) return;
            if (advanced["avoidFullScreenPolicy"] != null) return;
            if (advanced["isEnableAvoidFullScreenHelper"]?.Type != JTokenType.Boolean) return;

            bool enabled = advanced["isEnableAvoidFullScreenHelper"].Value<bool>();
            var policy = enabled
                ? (int)AvoidFullScreenPolicy.WorkArea
                : (int)AvoidFullScreenPolicy.Disabled;
            advanced["avoidFullScreenPolicy"] = policy;

            // 即使清理后的 JSON 写盘失败，内存中的旧值也要完成迁移，
            // 否则派生布尔值会把旧版 false 覆盖成默认 policy 的开启状态。
            if (Settings?.Advanced != null)
            {
                Settings.Advanced.AvoidFullScreenPolicy = (AvoidFullScreenPolicy)policy;
                Settings.Advanced.IsEnableAvoidFullScreenHelper = enabled;
            }

            hasChanges = true;
        }

        private static void EnsureDefaultConfigSchemaIncludesIgnoredNullKeys(JObject defaultConfigObj)
        {
            if (defaultConfigObj == null) return;
            if (defaultConfigObj["appearance"] is JObject appearance)
            {
                // 这些属性同时具备 NullValueHandling.Ignore 且默认值为 null，
                // 不会出现在默认 JObject 中。CleanupObsoleteSettings 会把它们
                // 误判为"过期"并立即 SaveSettingsToFile 删除，于是用户自建语录
                // 被静默清空。补成 null 占位让 RemoveObsoleteProperties 放行。
                foreach (var ignoredKey in new[] { "hitokotoCategories", "customTipsSchemes", "enabledPresetTipsSources" })
                {
                    if (!appearance.ContainsKey(ignoredKey))
                        appearance[ignoredKey] = JValue.CreateNull();
                }
            }
        }

        private void RemoveObsoleteProperties(JObject userObj, JObject defaultObj, ref bool hasChanges)
        {
            if (userObj == null || defaultObj == null)
                return;

            // 获取需要删除的键列表（避免在遍历时修改集合）
            List<string> keysToRemove = new List<string>();

            foreach (var property in userObj.Properties())
            {
                string propertyName = property.Name;

                // 如果默认配置中不存在该属性，标记为删除
                if (!defaultObj.ContainsKey(propertyName))
                {
                    keysToRemove.Add(propertyName);
                    continue;
                }

                // 如果两个属性都是对象类型，递归比较
                JToken userValue = property.Value;
                JToken defaultValue = defaultObj[propertyName];

                if (userValue != null && defaultValue != null)
                {
                    if (userValue.Type == JTokenType.Object && defaultValue.Type == JTokenType.Object)
                    {
                        RemoveObsoleteProperties(userValue as JObject, defaultValue as JObject, ref hasChanges);
                    }
                    // 处理数组中的对象（如自定义图标列表等）
                    else if (userValue.Type == JTokenType.Array && defaultValue.Type == JTokenType.Array)
                    {
                        JArray userArray = userValue as JArray;
                        JArray defaultArray = defaultValue as JArray;

                        if (userArray != null && defaultArray != null && userArray.Count > 0 && defaultArray.Count > 0)
                        {
                            // 如果数组元素是对象，比较第一个元素的属性结构
                            if (userArray[0].Type == JTokenType.Object && defaultArray[0].Type == JTokenType.Object)
                            {
                                for (int i = 0; i < userArray.Count; i++)
                                {
                                    if (userArray[i] is JObject userItemObj && defaultArray[0] is JObject defaultItemObj)
                                    {
                                        RemoveObsoleteProperties(userItemObj, defaultItemObj, ref hasChanges);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            // 删除标记的键
            foreach (string key in keysToRemove)
            {
                userObj.Remove(key);
                hasChanges = true;
            }
        }

        internal void ApplyQuickPanelBottomOffset(double offset)
        {
            LeftSidePanel.BeginAnimation(FrameworkElement.MarginProperty, null);
            RightSidePanel.BeginAnimation(FrameworkElement.MarginProperty, null);
            LeftUnFoldButtonQuickPanel.BeginAnimation(FrameworkElement.MarginProperty, null);
            RightUnFoldButtonQuickPanel.BeginAnimation(FrameworkElement.MarginProperty, null);

            // 这里按 Margin 直接改位置（拖动、加载设置都会走到）：先清掉弹簧偏移再写
            SnapFloatingBarMotionToLayout();

            var leftPanelMargin = LeftSidePanel.Margin;
            LeftSidePanel.Margin = new Thickness(leftPanelMargin.Left, leftPanelMargin.Top, leftPanelMargin.Right, offset);

            var rightPanelMargin = RightSidePanel.Margin;
            RightSidePanel.Margin = new Thickness(rightPanelMargin.Left, rightPanelMargin.Top, rightPanelMargin.Right, offset);

            var leftQuickPanelMargin = LeftUnFoldButtonQuickPanel.Margin;
            LeftUnFoldButtonQuickPanel.Margin = new Thickness(leftQuickPanelMargin.Left, leftQuickPanelMargin.Top, leftQuickPanelMargin.Right, offset);

            var rightQuickPanelMargin = RightUnFoldButtonQuickPanel.Margin;
            RightUnFoldButtonQuickPanel.Margin = new Thickness(rightQuickPanelMargin.Left, rightQuickPanelMargin.Top, rightQuickPanelMargin.Right, offset);
        }

        internal void ApplyQuickPanelOpacity(double opacity)
        {
            if (LeftUnFoldButtonQuickPanel != null)
                LeftUnFoldButtonQuickPanel.Opacity = opacity;
            if (RightUnFoldButtonQuickPanel != null)
                RightUnFoldButtonQuickPanel.Opacity = opacity;
            if (LeftSidePanel != null)
                LeftSidePanel.Opacity = opacity;
            if (RightSidePanel != null)
                RightSidePanel.Opacity = opacity;
        }

        /// <summary>
        /// 按当前是否处于 PPT 放映状态应用浮动栏透明度。
        /// </summary>
        internal void ApplyFloatingBarOpacityForCurrentMode()
        {
            if (ViewboxFloatingBar == null || Settings?.Appearance == null) return;

            ViewboxFloatingBar.Opacity = IsInPPTPresentationMode
                ? Settings.Appearance.ViewboxFloatingBarOpacityInPPTValue
                : Settings.Appearance.ViewboxFloatingBarOpacityValue;
        }

        /// <summary>
        /// 应用浮动栏菜单透明度（根据当前是否在 PPT 模式下选择对应设置值）
        /// </summary>
        internal void ApplyFloatingBarMenuOpacity()
        {
            double opacity = IsInPPTPresentationMode
                ? Settings.Appearance.FloatingBarMenuOpacityInPPT
                : Settings.Appearance.FloatingBarMenuOpacity;

            if (PenPalettePopupContent != null) PenPalettePopupContent.Opacity = opacity;
            if (EraserPopupContent != null) EraserPopupContent.Opacity = opacity;
            if (MainToolsPopupContent != null) MainToolsPopupContent.Opacity = opacity;
            if (ShapeDrawPopupContent != null) ShapeDrawPopupContent.Opacity = opacity;
            if (FloatingBarGesturePopupContent != null) FloatingBarGesturePopupContent.Opacity = opacity;
        }

        /// <summary>
        /// 应用白板菜单透明度
        /// </summary>
        internal void ApplyBoardMenuOpacity()
        {
            double opacity = Settings.Appearance.BoardMenuOpacity;

            if (BoardGesturePopupContent != null) BoardGesturePopupContent.Opacity = opacity;
            if (BackgroundPalettePopupContent != null) BackgroundPalettePopupContent.Opacity = opacity;
            if (BoardPenPalettePopupContent != null) BoardPenPalettePopupContent.Opacity = opacity;
            if (BoardEraserPopupContent != null) BoardEraserPopupContent.Opacity = opacity;
            if (BoardShapeDrawPopupContent != null) BoardShapeDrawPopupContent.Opacity = opacity;
            if (BoardImageOptionsPopupContent != null) BoardImageOptionsPopupContent.Opacity = opacity;
            if (BoardToolsPopupContent != null) BoardToolsPopupContent.Opacity = opacity;
        }
    }
}
