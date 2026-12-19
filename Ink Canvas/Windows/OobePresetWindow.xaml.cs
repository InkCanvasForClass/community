using Ink_Canvas.Windows.SettingsViews.Handy;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Screen = System.Windows.Forms.Screen;

namespace Ink_Canvas.Windows
{
    public partial class OobePresetWindow : HandyChromeWindow
    {
        public enum PresetKind { None, Standard, Lite }

        public PresetKind SelectedPreset { get; private set; } = PresetKind.None;

        private readonly double _designMinWidth;
        private readonly double _designMinHeight;

        public OobePresetWindow()
        {
            var isDark = OobeWindowChrome.ResolveIsDark();
            OobeWindowChrome.ApplyApplicationTheme();
            InitializeComponent();
            _designMinWidth = MinWidth;
            _designMinHeight = MinHeight;
            Resources.MergedDictionaries.Add(SettingsSurfaceResources.Create(isDark, false));
            OobeWindowChrome.Apply(this);
            OobeWindowChrome.ApplyBackdrop(
                this, SettingsManager.Settings?.Appearance?.WindowBackdrop ?? "None");
        }

        #region 高DPI/多屏自适应窗口控制

        private void GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out double screenLeftDip, out double screenTopDip)
        {
            var windowHandle = new WindowInteropHelper(this).Handle;
            var currentScreen = Screen.FromHandle(windowHandle);
            var workingArea = currentScreen.WorkingArea;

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
            screenLeftDip = workingArea.Left / dpiScaleX;
            screenTopDip = workingArea.Top / dpiScaleY;
        }

        private void ApplyWorkAreaConstraints(double workAreaWidthDip, double workAreaHeightDip)
        {
            this.MinWidth = Math.Min(_designMinWidth, workAreaWidthDip);
            this.MinHeight = Math.Min(_designMinHeight, workAreaHeightDip);
            this.MaxWidth = double.PositiveInfinity;
            this.MaxHeight = double.PositiveInfinity;

            if (this.WindowState == WindowState.Normal)
            {
                if (this.Width > workAreaWidthDip) this.Width = workAreaWidthDip;
                if (this.Height > workAreaHeightDip) this.Height = workAreaHeightDip;
            }
        }

        private void SetMaxSizeAndCenter()
        {
            if (!this.IsLoaded) return;

            GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out double screenLeftDip, out double screenTopDip);

            ApplyWorkAreaConstraints(workAreaWidthDip, workAreaHeightDip);

            if (this.WindowState == WindowState.Normal)
            {
                this.Left = screenLeftDip + (workAreaWidthDip - this.ActualWidth) / 2;
                this.Top = screenTopDip + (workAreaHeightDip - this.ActualHeight) / 2;
            }
        }

        protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
        {
            base.OnDpiChanged(oldDpi, newDpi);
            if (!this.IsLoaded) return;

            GetWorkAreaSize(out double workAreaWidthDip, out double workAreaHeightDip, out _, out _);
            ApplyWorkAreaConstraints(workAreaWidthDip, workAreaHeightDip);
        }

        #endregion

        private void OobePresetWindow_OnLoaded(object sender, RoutedEventArgs e)
        {
            SetMaxSizeAndCenter();
        }

        private void OobePresetWindow_OnClosing(object sender, CancelEventArgs e)
        {
        }

        private void SelectPreset(PresetKind kind)
        {
            SelectedPreset = kind;

            // 重置所有卡片边框
            var defaultBrush = TryFindResource("SettingsCardBorderBrush") as Brush
                               ?? TryFindResource("BorderBrush") as Brush;
            if (defaultBrush != null)
            {
                CardStandard.BorderBrush = defaultBrush;
                CardLite.BorderBrush = defaultBrush;
            }
            IconStandard.Opacity = 0;
            IconLite.Opacity = 0;

            var accentBrush = TryFindResource("PrimaryBrush") as Brush;
            if (accentBrush != null)
            {
                switch (kind)
                {
                    case PresetKind.Standard:
                        CardStandard.BorderBrush = accentBrush;
                        IconStandard.Opacity = 1;
                        break;
                    case PresetKind.Lite:
                        CardLite.BorderBrush = accentBrush;
                        IconLite.Opacity = 1;
                        break;
                }
            }

            BtnApply.IsEnabled = kind != PresetKind.None;
        }

        private void CardStandard_Click(object sender, MouseButtonEventArgs e) => SelectPreset(PresetKind.Standard);

        private void CardLite_Click(object sender, MouseButtonEventArgs e) => SelectPreset(PresetKind.Lite);

        private void BtnApply_Click(object sender, RoutedEventArgs e)
        {
            if (SelectedPreset == PresetKind.None) return;
            DialogResult = true;
            Close();
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            DialogResult = false;
            Close();
        }

        // ── 预设定义 ────────────────────────────────────────────────────────

        /// <summary>
        /// 课堂标准配置：适合大多数教学场景，启用 PPT 联动、自动保存、手势等。
        /// </summary>
        public static void ApplyStandard(Settings settings)
        {
            if (settings == null) return;

            // 启动与隐私
            settings.Startup.IsFoldAtStartup = true;
            settings.Startup.IsAutoUpdate = true;
            settings.Startup.CrashAction = 2; // 弹窗重启
            settings.Startup.TelemetryUploadLevel = settings.Startup.HasAcceptedTelemetryPrivacy
                ? TelemetryUploadLevel.Extended
                : TelemetryUploadLevel.None;

            // 画板与墨迹
            settings.Canvas.IsShowCursor = false;
            settings.Canvas.MouseCursorType = 0;
            settings.Canvas.CustomMouseCursorPath = "";
            settings.CursorSettingsMigrated = true;
            settings.Canvas.DisablePressure = false;
            settings.Canvas.HideStrokeWhenSelecting = false;
            settings.Canvas.EnablePalmEraser = false;
            settings.Canvas.IsEnableAnnotationDotHint = false;

            // 墨迹纠正
            settings.InkToShape.IsInkToShapeEnabled = true;

            // 手势
            settings.Gesture.IsEnableTwoFingerZoom = false;
            settings.Gesture.IsEnableTwoFingerTranslate = true;

            // 个性化
            settings.Appearance.Theme = 2;
            settings.Appearance.WindowBackdrop = "Acrylic";
            settings.Appearance.EnableSplashScreen = true;
            settings.Appearance.EnableTrayIcon = true;
            settings.Appearance.IsShowQuickPanel = true;
            settings.Appearance.EnableGlobalHotkeys = false;
            settings.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = false;
            settings.Appearance.EnableHotkeysInMouseMode = false;

            // PPT 联动
            settings.PowerPointSettings.PowerPointSupport = true;
            settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint = true;
            settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint = true;
            settings.PowerPointSettings.EnablePPTTimeCapsule = true;
            settings.PowerPointSettings.PPTTimeCapsulePosition = 1;
            settings.PowerPointSettings.PPTTimeCapsuleOpacity = 1.0;
            settings.PowerPointSettings.PPTTimeCapsuleScale = 1.0;
            settings.PowerPointSettings.PPTLinkMode = PPTLinkMode.Agent;
            settings.PowerPointSettings.ShowPPTButton = true;
            settings.PowerPointSettings.PPTButtonsDisplayOption = 2222;
            settings.PowerPointSettings.EnablePPTButtonPageClickable = true;
            settings.PowerPointSettings.EnablePPTButtonLongPressPageTurn = true;
            settings.PowerPointSettings.ShowPPTSidebarByDefault = false;
            settings.PowerPointSettings.ShowPPTModePrompt = false;
            settings.PowerPointSettings.IsShowCanvasAtNewSlideShow = false;
            settings.PowerPointSettings.IsNoClearStrokeOnSelectWhenInPowerPoint = true;
            settings.PowerPointSettings.IsShowStrokeOnSelectInPowerPoint = false;
            settings.PowerPointSettings.IsNotifyPreviousPage = true;
            settings.PowerPointSettings.IsNotifyHiddenPage = false;
            settings.PowerPointSettings.IsNotifyAutoPlayPresentation = true;
            settings.PowerPointSettings.EnableWppProcessKill = true;
            settings.PowerPointSettings.EnablePowerPointEnhancement = false;
            settings.PowerPointSettings.SkipAnimationsWhenGoNext = false;

            // 自动化
            settings.Automation.IsAutoFoldInPPTSlideShow = false;
            settings.Automation.IsEnableAutoSaveStrokes = true;
            settings.Automation.IsAutoSaveScreenshotAtClear = false;
            settings.Automation.IsSaveScreenshotsInDateFolders = false;
            if (settings.Automation.FloatingWindowInterceptor != null)
                settings.Automation.FloatingWindowInterceptor.IsEnabled = false;

            // 随机点名
            settings.RandSettings.ShowRandomAndSingleDraw = true;

            // 高级
            settings.Advanced.IsLogEnabled = true;
        }

        /// <summary>
        /// 简洁轻量配置：最小化后台行为，适合简单批注场景。
        /// </summary>
        public static void ApplyLite(Settings settings)
        {
            if (settings == null) return;

            // 启动与隐私
            settings.Startup.IsFoldAtStartup = true;
            settings.Startup.IsAutoUpdate = true;
            settings.Startup.CrashAction = 0;
            settings.Startup.TelemetryUploadLevel = TelemetryUploadLevel.None;

            // 画板与墨迹
            settings.Canvas.IsShowCursor = false;
            settings.Canvas.MouseCursorType = 0;
            settings.Canvas.CustomMouseCursorPath = "";
            settings.CursorSettingsMigrated = true;
            settings.Canvas.DisablePressure = false;
            settings.Canvas.HideStrokeWhenSelecting = true;
            settings.Canvas.EnablePalmEraser = false;

            // 墨迹纠正
            settings.InkToShape.IsInkToShapeEnabled = false;

            // 手势
            settings.Gesture.IsEnableTwoFingerZoom = false;
            settings.Gesture.IsEnableTwoFingerTranslate = false;

            // 个性化
            settings.Appearance.Theme = 2; // 跟随系统
            settings.Appearance.WindowBackdrop = "None";
            settings.Appearance.EnableSplashScreen = false;
            settings.Appearance.EnableTrayIcon = true;
            settings.Appearance.IsShowQuickPanel = false;
            settings.Appearance.EnableGlobalHotkeys = false;
            settings.Appearance.AllowPluginHotkeysWhenGlobalHotkeysOff = false;
            settings.Appearance.EnableHotkeysInMouseMode = false;

            // PPT 联动
            settings.PowerPointSettings.PowerPointSupport = true;
            settings.PowerPointSettings.IsAutoSaveStrokesInPowerPoint = true;
            settings.PowerPointSettings.IsAutoSaveScreenShotInPowerPoint = true;
            settings.PowerPointSettings.EnablePPTTimeCapsule = false;

            // 自动化
            settings.Automation.IsAutoFoldInPPTSlideShow = false;
            settings.Automation.IsEnableAutoSaveStrokes = true;
            settings.Automation.IsAutoSaveScreenshotAtClear = true;
            settings.Automation.IsSaveScreenshotsInDateFolders = false;
            if (settings.Automation.FloatingWindowInterceptor != null)
                settings.Automation.FloatingWindowInterceptor.IsEnabled = false;

            // 随机点名
            settings.RandSettings.ShowRandomAndSingleDraw = true;

            // 高级
            settings.Advanced.IsLogEnabled = true;
        }
    }
}
