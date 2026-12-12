using Ink_Canvas.Helpers;
using Ink_Canvas.Properties;
using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using SettingsNavItem = Ink_Canvas.Windows.SettingsViews.Handy.SettingsNavItem;
using Screen = System.Windows.Forms.Screen;

namespace Ink_Canvas.Windows
{
    /// <summary>
    /// 首次启动体验(OOBE)窗口。使用 HandyControls 的导航与步骤条,
    /// 引导用户依次完成欢迎页、8 个配置步骤与完成摘要页。
    /// </summary>
    public partial class OobeWindow : HandyControl.Controls.Window
    {
        private readonly Settings _settings;

        // 视图状态: -1 = 欢迎; 0..7 = 步骤; 8 = 完成
        private const int WelcomeIndex = -1;
        private const int FinishIndex = 8;
        private const int StepCount = 8;
        private const int MaxStepIndex = StepCount - 1;

        private int _currentStep = WelcomeIndex;
        private bool _suppressNavSelection;

        // 当前已应用的背景选项：亚克力（自动）/亚克力 10/11 在部分系统上是同一底层效果，
        // 名称变化时不需要重新应用，否则窗口会闪一下。
        private string _appliedBackdropName;

        private FrameworkElement[] _stepPanels;
        private SettingsNavItem[] _navItems;

        private static readonly TimeSpan SlideDuration = TimeSpan.FromMilliseconds(280);
        private static readonly IEasingFunction SlideEase = new CubicEase { EasingMode = EasingMode.EaseOut };

        public OobeWindow(Settings settings)
        {
            if (settings == null) throw new ArgumentNullException(nameof(settings));

            _settings = settings;
            var isDark = OobeWindowChrome.ResolveIsDark();
            OobeWindowChrome.ApplyApplicationTheme();
            InitializeComponent();
            // 记录 XAML 中的设计最小尺寸，实际生效值会按屏幕工作区收敛
            _designMinWidth = MinWidth;
            _designMinHeight = MinHeight;
            OobeWindowChrome.Apply(this);
            Resources.MergedDictionaries.Add(
                Ink_Canvas.Windows.SettingsViews.Handy.SettingsSurfaceResources.Create(isDark));

            Opacity = 0;

            _stepPanels = new FrameworkElement[]
            {
                StepTelemetryPanel,
                StepCanvasPanel,
                StepGesturesPanel,
                StepAppearancePanel,
                StepPPTPanel,
                StepAutomationPanel,
                StepLuckyRandomPanel,
                StepAdvancedPanel,
            };

            _navItems = new[]
            {
                NavItemTelemetry,
                NavItemCanvas,
                NavItemGestures,
                NavItemAppearance,
                NavItemPPT,
                NavItemAutomation,
                NavItemLuckyRandom,
                NavItemAdvanced,
            };

            InitializeFromSettings();
            UpdateView(animateDirection: 0, instant: true);
            SyncNavSelection();
        }

        #region Settings IO

        private void InitializeFromSettings()
        {
            try
            {
                if (_settings.Startup != null)
                {
                    ComboBoxTelemetryUploadLevel.SelectedIndex = (int)_settings.Startup.TelemetryUploadLevel;
                    CardFoldAtStartup.IsOn = _settings.Startup.IsFoldAtStartup;
                    CardAutoUpdate.IsOn = _settings.Startup.IsAutoUpdate;
                    int crashAction = _settings.Startup.CrashAction;
                    if (crashAction < 0 || crashAction > 2) crashAction = 0;
                    ComboBoxCrashAction.SelectedIndex = crashAction;
                    CheckBoxPrivacyAccepted.IsChecked = _settings.Startup.HasAcceptedTelemetryPrivacy;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Canvas != null)
                {
                    CardShowCursor.IsOn = _settings.Canvas.IsShowCursor;
                    CardDisablePressure.IsOn = _settings.Canvas.DisablePressure;
                    CardHideStrokeWhenSelecting.IsOn = _settings.Canvas.HideStrokeWhenSelecting;
                    CardEnablePalmEraser.IsOn = _settings.Canvas.EnablePalmEraser;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Gesture != null)
                {
                    CardTwoFingerZoom.IsOn = _settings.Gesture.IsEnableTwoFingerZoom;
                    CardTwoFingerTranslate.IsOn = _settings.Gesture.IsEnableTwoFingerTranslate;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.InkToShape != null)
                {
                    CardInkToShapeEnabled.IsOn = _settings.InkToShape.IsInkToShapeEnabled;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Appearance != null)
                {
                    int themeIndex = _settings.Appearance.Theme;
                    if (themeIndex < 0 || themeIndex > 2) themeIndex = 2;
                    ComboBoxTheme.SelectedIndex = themeIndex;
                    SelectComboBoxItemByTag(ComboBoxWindowBackdrop, _settings.Appearance.WindowBackdrop);
                    CardEnableSplashScreen.IsOn = _settings.Appearance.EnableSplashScreen;
                    CardEnableTrayIcon.IsOn = _settings.Appearance.EnableTrayIcon;
                    CardShowQuickPanel.IsOn = _settings.Appearance.IsShowQuickPanel;
                    CardEnableHotkeysInMouseMode.IsOn = _settings.Appearance.EnableHotkeysInMouseMode;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.PowerPointSettings != null)
                {
                    CardPPTSupport.IsOn = _settings.PowerPointSettings.PowerPointSupport;
                    CardPPTAutoSaveStrokes.IsOn = _settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint;
                    CardPPTAutoSaveScreenshots.IsOn = _settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint;
                    CardPPTTimeCapsule.IsOn = _settings.PowerPointSettings.EnablePPTTimeCapsule;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Automation != null)
                {
                    CardAutoFoldInPPTSlideShow.IsOn = _settings.Automation.IsAutoFoldInPPTSlideShow;
                    CardEnableAutoSaveStrokes.IsOn = _settings.Automation.IsEnableAutoSaveStrokes;
                    if (_settings.Automation.FloatingWindowInterceptor != null)
                    {
                        CardFloatingWindowInterceptor.IsOn = _settings.Automation.FloatingWindowInterceptor.IsEnabled;
                    }
                    CardAutoSaveStrokesAtClear.IsOn = _settings.Automation.IsAutoSaveScreenshotAtClear;
                    CardSaveScreenshotsInDateFolders.IsOn = _settings.Automation.IsSaveScreenshotsInDateFolders;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.RandSettings != null)
                {
                    CardShowRandomAndSingleDraw.IsOn = _settings.RandSettings.ShowRandomAndSingleDraw;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Advanced != null)
                {
                    CardIsLogEnabled.IsOn = _settings.Advanced.IsLogEnabled;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
        }

        private void ApplySelection()
        {
            try
            {
                if (_settings.Startup != null)
                {
                    int level = ComboBoxTelemetryUploadLevel.SelectedIndex;
                    if (level < 0) level = 0;
                    _settings.Startup.TelemetryUploadLevel = (TelemetryUploadLevel)level;
                    _settings.Startup.IsFoldAtStartup = CardFoldAtStartup.IsOn;
                    _settings.Startup.IsAutoUpdate = CardAutoUpdate.IsOn;
                    int crashAction = ComboBoxCrashAction.SelectedIndex;
                    if (crashAction < 0 || crashAction > 2) crashAction = 0;
                    _settings.Startup.CrashAction = crashAction;
                    _settings.Startup.HasAcceptedTelemetryPrivacy = CheckBoxPrivacyAccepted.IsChecked == true;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Canvas != null)
                {
                    _settings.Canvas.IsShowCursor = CardShowCursor.IsOn;
                    _settings.Canvas.DisablePressure = CardDisablePressure.IsOn;
                    _settings.Canvas.HideStrokeWhenSelecting = CardHideStrokeWhenSelecting.IsOn;
                    _settings.Canvas.EnablePalmEraser = CardEnablePalmEraser.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Gesture != null)
                {
                    _settings.Gesture.IsEnableTwoFingerZoom = CardTwoFingerZoom.IsOn;
                    _settings.Gesture.IsEnableTwoFingerTranslate = CardTwoFingerTranslate.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.InkToShape != null)
                {
                    _settings.InkToShape.IsInkToShapeEnabled = CardInkToShapeEnabled.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Appearance != null)
                {
                    int themeIndex = ComboBoxTheme.SelectedIndex;
                    if (themeIndex < 0) themeIndex = 2;
                    _settings.Appearance.Theme = themeIndex;
                    _settings.Appearance.WindowBackdrop = GetSelectedComboBoxTag(ComboBoxWindowBackdrop, "None");
                    _settings.Appearance.EnableSplashScreen = CardEnableSplashScreen.IsOn;
                    _settings.Appearance.EnableTrayIcon = CardEnableTrayIcon.IsOn;
                    _settings.Appearance.IsShowQuickPanel = CardShowQuickPanel.IsOn;
                    _settings.Appearance.EnableHotkeysInMouseMode = CardEnableHotkeysInMouseMode.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.PowerPointSettings != null)
                {
                    _settings.PowerPointSettings.PowerPointSupport = CardPPTSupport.IsOn;
                    _settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint = CardPPTAutoSaveStrokes.IsOn;
                    _settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint = CardPPTAutoSaveScreenshots.IsOn;
                    _settings.PowerPointSettings.EnablePPTTimeCapsule = CardPPTTimeCapsule.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Automation != null)
                {
                    _settings.Automation.IsAutoFoldInPPTSlideShow = CardAutoFoldInPPTSlideShow.IsOn;
                    _settings.Automation.IsEnableAutoSaveStrokes = CardEnableAutoSaveStrokes.IsOn;
                    _settings.Automation.IsAutoSaveScreenshotAtClear = CardAutoSaveStrokesAtClear.IsOn;
                    _settings.Automation.IsSaveScreenshotsInDateFolders = CardSaveScreenshotsInDateFolders.IsOn;
                    if (_settings.Automation.FloatingWindowInterceptor != null)
                    {
                        _settings.Automation.FloatingWindowInterceptor.IsEnabled = CardFloatingWindowInterceptor.IsOn;
                    }
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.RandSettings != null)
                {
                    _settings.RandSettings.ShowRandomAndSingleDraw = CardShowRandomAndSingleDraw.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }

            try
            {
                if (_settings.Advanced != null)
                {
                    _settings.Advanced.IsLogEnabled = CardIsLogEnabled.IsOn;
                }
            }
            catch (Exception ex) { System.Diagnostics.Debug.WriteLine(ex); }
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

        private void ComboBoxWindowBackdrop_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (ComboBoxWindowBackdrop == null) return;

            var backdropName = GetSelectedComboBoxTag(ComboBoxWindowBackdrop, "None");
            var isDark = OobeWindowChrome.ResolveIsDark();
            // 亚克力（自动）与亚克力 11（Win11）/ 亚克力 10（Win10）底层是同一个 DWM 效果，
            // 只是选项名不同，直接同步名称即可，不必重新走一遍应用流程。
            if (!string.IsNullOrEmpty(_appliedBackdropName) &&
                string.Equals(
                    WindowBackdropHelper.GetEffectiveBackdropKey(_appliedBackdropName, isDark),
                    WindowBackdropHelper.GetEffectiveBackdropKey(backdropName, isDark),
                    StringComparison.Ordinal))
            {
                _appliedBackdropName = backdropName;
                return;
            }

            OobeWindowChrome.ApplyBackdrop(this, backdropName);
            _appliedBackdropName = backdropName;
            // 按当前 Windows 版本把系统不支持的效果置灰，并同步选中项的提示。
            Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdropSupportStates(ComboBoxWindowBackdrop);
        }

        private void ComboBoxTheme_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            // 初始化时 InitializeFromSettings 会设置 SelectedIndex，此时窗口尚未加载，
            // 统一交给构造函数应用，避免半成品窗口重复换肤。
            if (!IsLoaded || ComboBoxTheme == null || _settings?.Appearance == null) return;

            int themeIndex = ComboBoxTheme.SelectedIndex;
            if (themeIndex < 0) themeIndex = 2;
            _settings.Appearance.Theme = themeIndex;

            var isDark = OobeWindowChrome.ResolveIsDark();
            OobeWindowChrome.ApplyApplicationTheme();
            try
            {
                HandyControl.Themes.ThemeManager.SetRequestedTheme(
                    this,
                    isDark ? HandyControl.Themes.ElementTheme.Dark : HandyControl.Themes.ElementTheme.Light);
            }
            catch
            {
                // 主题服务尚未就绪时忽略。
            }

            // 窗口背景是上次按旧主题算好的静态快照，换肤后必须重新应用，
            // 否则深色模式下仍保留浅色底板（窗口看起来依然是白色）。
            // ApplyBackdrop 内部会按“是否生效”同步表面画刷（无背景时回退不透明色）。
            OobeWindowChrome.ApplyBackdrop(this, GetSelectedComboBoxTag(ComboBoxWindowBackdrop, "None"));
        }

        #endregion

        #region Navigation

        private void BtnStartWelcome_Click(object sender, RoutedEventArgs e)
        {
            NavigateTo(0, direction: 1);
        }

        private void BtnUsePreset_Click(object sender, RoutedEventArgs e)
        {
            var presetWindow = new OobePresetWindow { Owner = this };
            bool? result = presetWindow.ShowDialog();
            if (result != true) return;

            switch (presetWindow.SelectedPreset)
            {
                case OobePresetWindow.PresetKind.Standard:
                    OobePresetWindow.ApplyStandard(_settings);
                    break;
                case OobePresetWindow.PresetKind.Lite:
                    OobePresetWindow.ApplyLite(_settings);
                    break;
                default:
                    return;
            }

            DialogResult = true;
            LogHelper.WriteLogToFile($"[Oobe] 用户选择预设方案完成向导: {presetWindow.SelectedPreset}", LogHelper.LogType.Info);
            Close();
        }

        private void BtnConfirm_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep == FinishIndex)
            {
                ApplySelection();
                DialogResult = true;
                LogHelper.WriteLogToFile("[Oobe] 首次启动向导已完成", LogHelper.LogType.Info);
                Close();
                return;
            }

            NavigateTo(_currentStep + 1, direction: 1);
        }

        private void BtnPreviousStep_Click(object sender, RoutedEventArgs e)
        {
            if (_currentStep <= WelcomeIndex) return;
            NavigateTo(_currentStep - 1, direction: -1);
        }

        private void NavItem_Click(object sender, RoutedEventArgs e)
        {
            if (_suppressNavSelection) return;

            int target = ResolveTargetFromNavItem(sender as SettingsNavItem);
            if (target == _currentStep) return;

            int direction = target > _currentStep ? 1 : -1;
            NavigateTo(target, direction);
        }

        private int ResolveTargetFromNavItem(SettingsNavItem item)
        {
            if (item == null) return _currentStep;
            if (item == NavItemWelcome) return WelcomeIndex;
            if (item == NavItemFinish) return FinishIndex;
            for (int i = 0; i < _navItems.Length; i++)
            {
                if (_navItems[i] == item) return i;
            }
            return _currentStep;
        }

        private void NavigateTo(int target, int direction)
        {
            if (target < WelcomeIndex) target = WelcomeIndex;
            if (target > FinishIndex) target = FinishIndex;
            _currentStep = target;
            UpdateView(direction);
            SyncNavSelection();
        }

        private void SyncNavSelection()
        {
            _suppressNavSelection = true;
            try
            {
                NavItemWelcome.IsSelected = _currentStep == WelcomeIndex;
                NavItemFinish.IsSelected = _currentStep == FinishIndex;
                for (int i = 0; i < _navItems.Length; i++)
                {
                    if (_navItems[i] != null) _navItems[i].IsSelected = _currentStep == i;
                }
            }
            finally
            {
                _suppressNavSelection = false;
            }
        }

        private void CheckBoxPrivacyAccepted_Changed(object sender, RoutedEventArgs e)
        {
            UpdateConfirmEnabled();
        }

        private bool _privacyDialogShown;

        private void HyperlinkPrivacy_Click(object sender, RoutedEventArgs e)
        {
            e.Handled = true;
            if (_privacyDialogShown) return;
            _privacyDialogShown = true;
            try
            {
                var dialog = new PrivacyAgreementWindow { Owner = this };
                bool? result = dialog.ShowDialog();
                if (result == true && dialog.UserAccepted)
                {
                    CheckBoxPrivacyAccepted.IsChecked = true;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
            finally
            {
                Dispatcher.BeginInvoke(new Action(() => _privacyDialogShown = false),
                    System.Windows.Threading.DispatcherPriority.Background);
            }
        }

        private void UpdateConfirmEnabled()
        {
            if (BtnConfirm == null) return;
            BtnConfirm.IsEnabled = true;
        }

        #endregion

        #region 高DPI/多屏自适应窗口控制

        private HwndSource _hwndSource;

        // XAML 中声明的设计最小尺寸；工作区更小时允许窗口继续缩小，避免窗口被撑出屏幕
        private double _designMinWidth;
        private double _designMinHeight;

        // 最大化前的窗口位置与尺寸，用于还原
        private double _originalLeft;
        private double _originalTop;
        private double _originalWidth;
        private double _originalHeight;
        private bool _wasMaximized;

        private void GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out double screenLeftDip, out double screenTopDip)
        {
            var windowHandle = new WindowInteropHelper(this).Handle;
            var currentScreen = Screen.FromHandle(windowHandle);
            var workingArea = currentScreen.WorkingArea;
            var screenBounds = currentScreen.Bounds;

            var source = PresentationSource.FromVisual(this);
            double dpiScaleX = 1.0;
            double dpiScaleY = 1.0;

            if (source?.CompositionTarget != null)
            {
                dpiScaleX = source.CompositionTarget.TransformToDevice.M11;
                dpiScaleY = source.CompositionTarget.TransformToDevice.M22;
            }

            workAreaWidthDip = workingArea.Width / dpiScaleX;
            workAreaHeightDip = workingArea.Height / dpiScaleY;
            screenLeftDip = screenBounds.Left / dpiScaleX;
            screenTopDip = screenBounds.Top / dpiScaleY;
        }

        /// <summary>
        /// 按当前屏幕工作区收敛窗口的最小/最大尺寸：最小尺寸不能大于工作区，
        /// 否则窗口会被硬撑出屏幕，表现为底部或左右两侧显示不全。
        /// </summary>
        private void ApplyWorkAreaConstraints(double workAreaWidthDip, double workAreaHeightDip)
        {
            this.MinWidth = Math.Min(_designMinWidth, workAreaWidthDip);
            this.MinHeight = Math.Min(_designMinHeight, workAreaHeightDip);
            this.MaxWidth = workAreaWidthDip;
            this.MaxHeight = workAreaHeightDip;
        }

        private void SetMaxSizeAndCenter()
        {
            if (!this.IsLoaded) return;

            GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out double screenLeftDip, out double screenTopDip);

            ApplyWorkAreaConstraints(workAreaWidthDip, workAreaHeightDip);

            this.Left = screenLeftDip + (workAreaWidthDip - this.ActualWidth) / 2;
            this.Top = screenTopDip + (workAreaHeightDip - this.ActualHeight) / 2;
        }

        private void SetMaxSizeOnly()
        {
            if (!this.IsLoaded) return;

            GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out _, out _);

            ApplyWorkAreaConstraints(workAreaWidthDip, workAreaHeightDip);
        }

        private void OobeWindow_OnStateChanged(object sender, EventArgs e)
        {
            if (this.WindowState == WindowState.Maximized)
            {
                // 记住最大化前的位置与尺寸；同时放开最大尺寸限制，否则最大化后窗口无法铺满屏幕，
                // 还原时也会因为尺寸被截断而跑出屏幕
                _originalLeft = this.Left;
                _originalTop = this.Top;
                _originalWidth = this.Width;
                _originalHeight = this.Height;
                _wasMaximized = true;
                this.MaxWidth = double.PositiveInfinity;
                this.MaxHeight = double.PositiveInfinity;
            }
            else if (this.WindowState == WindowState.Normal && _wasMaximized)
            {
                this.Left = _originalLeft;
                this.Top = _originalTop;
                this.Width = _originalWidth;
                this.Height = _originalHeight;
                _wasMaximized = false;
                SetMaxSizeOnly();
            }
            else if (this.WindowState == WindowState.Normal)
            {
                SetMaxSizeOnly();
            }

            // 最小化/最大化后 DWM 可能丢掉 AccentPolicy 亚克力或系统背景，
            // 状态恢复后重新应用一次。
            if (this.WindowState != WindowState.Minimized && IsLoaded)
            {
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    if (this.WindowState != WindowState.Minimized)
                    {
                        OobeWindowChrome.ApplyBackdrop(
                            this, GetSelectedComboBoxTag(ComboBoxWindowBackdrop, "None"));
                    }
                }), System.Windows.Threading.DispatcherPriority.Loaded);
            }
        }

        private void RegisterDpiChangedListener()
        {
            _hwndSource = PresentationSource.FromVisual(this) as HwndSource;
            _hwndSource?.AddHook(DpiChangedWndProc);
        }

        private void UnregisterDpiChangedListener()
        {
            _hwndSource?.RemoveHook(DpiChangedWndProc);
            _hwndSource = null;
        }

        private IntPtr DpiChangedWndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            const int WM_DPICHANGED = 0x02E0;
            if (msg == WM_DPICHANGED)
            {
                SetMaxSizeAndCenter();
                handled = true;
            }
            return IntPtr.Zero;
        }

        #endregion

        private void OobeWindow_OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            UnregisterDpiChangedListener();
        }

        private void OobeWindow_OnLoaded(object sender, RoutedEventArgs e)
        {
            // 按当前 Windows 版本把系统不支持的效果置灰（悬停提示所需的最低版本号）。
            Ink_Canvas.Helpers.WindowBackdropHelper.ApplyBackdropSupportStates(ComboBoxWindowBackdrop);

            try
            {
                var animation = new DoubleAnimation
                {
                    From = 0,
                    To = 1,
                    Duration = TimeSpan.FromMilliseconds(260),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                // 淡入期间窗口是分层窗口，Win10 亚克力不会绘制；动画结束后重新应用一次。
                animation.Completed += (_, __) =>
                {
                    try
                    {
                        OobeWindowChrome.ApplyBackdrop(this, GetSelectedComboBoxTag(ComboBoxWindowBackdrop, "None"));
                    }
                    catch
                    {
                        // 背景重应用失败时保持当前效果。
                    }
                };
                BeginAnimation(OpacityProperty, animation);
            }
            catch
            {
                Opacity = 1;
            }

            SetMaxSizeAndCenter();
            RegisterDpiChangedListener();
        }

        private void UpdateView(int animateDirection, bool instant = false)
        {
            try
            {
                bool isWelcome = _currentStep == WelcomeIndex;
                bool isFinish = _currentStep == FinishIndex;
                bool isStep = !isWelcome && !isFinish;

                WelcomePanel.Visibility = isWelcome ? Visibility.Visible : Visibility.Collapsed;
                StepScrollViewer.Visibility = isStep ? Visibility.Visible : Visibility.Collapsed;
                FinishPanel.Visibility = isFinish ? Visibility.Visible : Visibility.Collapsed;

                if (isStep)
                {
                    for (int i = 0; i < _stepPanels.Length; i++)
                    {
                        _stepPanels[i].Visibility = i == _currentStep ? Visibility.Visible : Visibility.Collapsed;
                    }

                    StepIndicatorText.Text = string.Format(Properties.OobeStrings.Oobe_StepFormat, _currentStep + 1, StepCount);
                    ApplyStepMeta(_currentStep);

                    if (StepScrollViewer != null) StepScrollViewer.ScrollToTop();
                }

                if (isFinish)
                {
                    BuildFinishSummary();
                }

                // 底部步骤条: 欢迎=第 1 项, 各步骤对应 0..7, 完成=最后一项
                int stepIndex = isWelcome ? 0 : (isFinish ? StepCount - 1 : _currentStep);
                AnimateProgress(stepIndex, instant);

                // Footer 步骤计数
                if (isWelcome) FooterStepText.Text = string.Empty;
                else if (isFinish) FooterStepText.Text = string.Format(Properties.OobeStrings.Oobe_StepFinishFormat, StepCount, StepCount);
                else FooterStepText.Text = $"{_currentStep + 1} / {StepCount}";

                // 上一步按钮: 欢迎页隐藏
                BtnPreviousStep.Visibility = isWelcome ? Visibility.Collapsed : Visibility.Visible;

                // 主按钮: 欢迎页隐藏(由欢迎页自身的"开始"按钮负责)
                BtnConfirm.Visibility = isWelcome ? Visibility.Collapsed : Visibility.Visible;
                if (isFinish)
                {
                    BtnConfirmText.Text = Properties.OobeStrings.Oobe_SaveAndStart;
                    BtnConfirmIcon.Text = OobeIcons.Accept;
                }
                else
                {
                    BtnConfirmText.Text = Properties.OobeStrings.Oobe_Next;
                    BtnConfirmIcon.Text = OobeIcons.ChevronRight;
                }

                UpdateConfirmEnabled();

                if (!instant && animateDirection != 0)
                {
                    AnimateContentSlide(animateDirection);
                }
                else
                {
                    StepHostTransform.X = 0;
                    StepHost.Opacity = 1;
                }
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        private void ApplyStepMeta(int step)
        {
            string title; string subtitle;
            switch (step)
            {
                case 0:
                    title = Properties.OobeStrings.Oobe_Step1Title;
                    subtitle = Properties.OobeStrings.Oobe_Step1Subtitle;
                    break;
                case 1:
                    title = Properties.OobeStrings.Oobe_Step2Title;
                    subtitle = Properties.OobeStrings.Oobe_Step2Subtitle;
                    break;
                case 2:
                    title = Properties.OobeStrings.Oobe_Step3Title;
                    subtitle = Properties.OobeStrings.Oobe_Step3Subtitle;
                    break;
                case 3:
                    title = ThemeStrings.Theme_GroupTitle;
                    subtitle = Properties.OobeStrings.Oobe_Step4Subtitle;
                    break;
                case 4:
                    title = Properties.OobeStrings.Oobe_Step5Title;
                    subtitle = Properties.OobeStrings.Oobe_Step5Subtitle;
                    break;
                case 5:
                    title = Properties.OobeStrings.Oobe_Step6Title;
                    subtitle = Properties.OobeStrings.Oobe_Step6Subtitle;
                    break;
                case 6:
                    title = RandomStrings.Random_Title;
                    subtitle = Properties.OobeStrings.Oobe_Step7Subtitle;
                    break;
                case 7:
                    title = Properties.OobeStrings.Oobe_Step8Title;
                    subtitle = Properties.OobeStrings.Oobe_Step8Subtitle;
                    break;
                default:
                    title = string.Empty; subtitle = string.Empty;
                    break;
            }

            StepTitleText.Text = title;
            StepSubtitleText.Text = subtitle;
        }

        private void BuildFinishSummary()
        {
            FinishSummaryHost.Children.Clear();

            string telemetryText;
            switch (ComboBoxTelemetryUploadLevel.SelectedIndex)
            {
                case 0: telemetryText = Properties.OobeStrings.Oobe_TelemetryNone; break;
                case 1: telemetryText = Properties.OobeStrings.Oobe_TelemetryBasic; break;
                default: telemetryText = Properties.OobeStrings.Oobe_TelemetryOptional; break;
            }

            string themeText;
            string backdropText = GetSelectedComboBoxContent(ComboBoxWindowBackdrop, ThemeStrings.Theme_WindowBackdrop_None);
            switch (ComboBoxTheme.SelectedIndex)
            {
                case 0: themeText = Properties.OobeStrings.Oobe_ThemeLight; break;
                case 1: themeText = FloatingBarStrings.OldUI_Dark; break;
                default: themeText = ThemeStrings.Theme_System; break;
            }

            AddSummaryRow(OobeIcons.Shield, Properties.OobeStrings.Oobe_SummaryTelemetryLevel, telemetryText);
            AddSummaryRow(OobeIcons.Sync, UpdateStrings.Header_AutoUpdate, BoolText(CardAutoUpdate.IsOn));
            AddSummaryRow(OobeIcons.Personalize, Properties.OobeStrings.Oobe_SummaryAppTheme, themeText);
            AddSummaryRow(OobeIcons.FullScreen, ThemeStrings.Theme_WindowBackdrop, backdropText);
            AddSummaryRow(OobeIcons.Slideshow, Properties.OobeStrings.Oobe_SummaryPPTLink, BoolText(CardPPTSupport.IsOn));
            AddSummaryRow(OobeIcons.TouchPointer, Properties.OobeStrings.Oobe_SummaryTwoFingerZoom,
                $"{BoolText(CardTwoFingerZoom.IsOn)} / {BoolText(CardTwoFingerTranslate.IsOn)}");
            AddSummaryRow(OobeIcons.Pin, Properties.OobeStrings.Oobe_SummaryTrayIcon, BoolText(CardEnableTrayIcon.IsOn));
            AddSummaryRow(OobeIcons.Document, Properties.OobeStrings.Oobe_SummaryLogEnabled, BoolText(CardIsLogEnabled.IsOn));
        }

        private static string BoolText(bool value) => value ? Properties.OobeStrings.Oobe_BoolEnabled : Properties.OobeStrings.Oobe_BoolDisabled;

        private static string GetSelectedComboBoxContent(ComboBox comboBox, string fallback)
        {
            return (comboBox?.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? fallback;
        }

        private void AddSummaryRow(string glyph, string label, string value)
        {
            var grid = new Grid { Margin = new Thickness(0, 2, 0, 2) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(180) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var fontIcon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons"),
                FontSize = 16,
                Opacity = 0.85
            };
            Grid.SetColumn(fontIcon, 0);
            grid.Children.Add(fontIcon);

            var labelBlock = new TextBlock
            {
                Text = label,
                Opacity = 0.85,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(labelBlock, 1);
            grid.Children.Add(labelBlock);

            var valueBlock = new TextBlock
            {
                Text = value,
                FontWeight = FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(valueBlock, 2);
            grid.Children.Add(valueBlock);

            FinishSummaryHost.Children.Add(grid);
        }

        private void AnimateProgress(int targetIndex, bool instant)
        {
            try
            {
                if (StepBar == null) return;

                if (instant)
                {
                    StepBar.BeginAnimation(HandyControl.Controls.StepBar.StepIndexProperty, null);
                    StepBar.StepIndex = targetIndex;
                    return;
                }

                var anim = new Int32Animation
                {
                    To = targetIndex,
                    Duration = TimeSpan.FromMilliseconds(320),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                StepBar.BeginAnimation(HandyControl.Controls.StepBar.StepIndexProperty, anim);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }
        }

        private void AnimateContentSlide(int direction)
        {
            // direction: 1 = 前进 (新内容从右滑入), -1 = 后退 (从左滑入)
            double from = direction > 0 ? 36 : -36;

            StepHostTransform.X = from;
            StepHost.Opacity = 0;

            var slide = new DoubleAnimation
            {
                From = from,
                To = 0,
                Duration = SlideDuration,
                EasingFunction = SlideEase
            };
            var fade = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = SlideDuration,
                EasingFunction = SlideEase
            };

            StepHostTransform.BeginAnimation(TranslateTransform.XProperty, slide);
            StepHost.BeginAnimation(OpacityProperty, fade);
        }
    }
}
