using Ink_Canvas.Helpers;
using Ink_Canvas.PalmEraserPreview;
using Ink_Canvas.SettingsHost;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using SettingsPageBase = Ink_Canvas.Windows.SettingsViews.Handy.SettingsPage;

namespace Ink_Canvas.Windows.SettingsViews.Pages
{
    public partial class PalmEraserAdvancedPage : SettingsPageBase
    {
        private TouchInput _previewTouchInput;
        private double _previewScaleX = 1;
        private double _previewScaleY = 1;

        public PalmEraserAdvancedPage()
        {
            InitializeComponent();
            Loaded += PageLoaded;
            Unloaded += PageUnloaded;
        }

        private void PageLoaded(object sender, RoutedEventArgs e)
        {
            SetupAdvancedPreview();
            SliderTouchHelper.AddTouchSupportToAllSliders(this);
        }

        private void PageUnloaded(object sender, RoutedEventArgs e)
        {
            PalmEraserPreviewBridge.Sample -= OnRawPreviewSample;
            AdvancedPreviewPage.SaveRequested -= SaveAdvancedSettings;
            _previewTouchInput?.Dispose();
            _previewTouchInput = null;
        }

        private void GoBack_Click(object sender, RoutedEventArgs e)
        {
            if (Window.GetWindow(this) is ISettingsPageHost host)
            {
                if (!host.TryGoBack())
                    host.NavigateToPage("PalmEraserPage");
            }
        }

        private void SetupAdvancedPreview()
        {
            var window = Window.GetWindow(this);
            if (window == null || AdvancedPreviewPage == null) return;

            var dpi = VisualTreeHelper.GetDpi(window);
            _previewScaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
            _previewScaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;

            var settings = SettingsManager.Settings;
            var record = settings.Advanced?.TouchCalibration;
            double sizeAdjustment = Math.Sqrt(Math.Clamp(record?.SizeAdjustment ?? 1, 0.5, 2));
            double palmWidthDip = (record?.OutlineWidth ?? 0) * sizeAdjustment;
            double palmHeightDip = (record?.OutlineHeight ?? 0) * sizeAdjustment;
            if (palmWidthDip <= 0 || palmHeightDip <= 0)
            {
                palmWidthDip = 120;
                palmHeightDip = 180;
            }
            var wpfMeasurement = record?.ResolveMeasurement("WPF");
            var rawMeasurement = record?.ResolveMeasurement("Raw");

            int screenWidth = 0, screenHeight = 0;
            try
            {
                var screen = System.Windows.Forms.Screen.FromHandle(
                    new WindowInteropHelper(window).Handle);
                screenWidth = screen.Bounds.Width;
                screenHeight = screen.Bounds.Height;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }

            AdvancedPreviewPage.Setup(
                _previewScaleX, _previewScaleY,
                palmWidthDip * _previewScaleX,
                palmHeightDip * _previewScaleY,
                (wpfMeasurement?.PalmArea ?? 0) * _previewScaleX * _previewScaleY,
                (wpfMeasurement?.FingerArea ?? 0) * _previewScaleX * _previewScaleY,
                (rawMeasurement?.PalmArea ?? 0) * _previewScaleX * _previewScaleY,
                (rawMeasurement?.FingerArea ?? 0) * _previewScaleX * _previewScaleY,
                0.5, 0.5,
                screenWidth, screenHeight);

            AdvancedPreviewPage.ApplySettings(BuildResult(settings));
            AdvancedPreviewPage.SyncSourceSelection(SourceMode.Auto);
            AdvancedPreviewPage.SetHidDevices(new List<(string Key, string Label)>());
            AdvancedPreviewPage.SyncHidDevice(string.Empty);
            AdvancedPreviewPage.SavePathNotice = "调整后点“应用高级设置”写入手掌擦配置";
            AdvancedPreviewPage.SaveRequested -= SaveAdvancedSettings;
            AdvancedPreviewPage.SaveRequested += SaveAdvancedSettings;

            PalmEraserPreviewBridge.Sample -= OnRawPreviewSample;
            PalmEraserPreviewBridge.Sample += OnRawPreviewSample;
            _previewTouchInput?.Dispose();
            _previewTouchInput = new TouchInput();
            _previewTouchInput.Sample += sample => AdvancedPreviewPage.SubmitSample(sample);
            _previewTouchInput.AttachFallback(AdvancedPreviewPage.HostElement);
        }

        private void OnRawPreviewSample(TouchSample sample)
        {
            AdvancedPreviewPage.SubmitSample(sample);
        }

        private static CalibrationResult BuildResult(Settings settings)
        {
            var canvas = settings.Canvas;
            AspectSource aspect = Enum.TryParse(canvas.PalmAspectSource, true, out AspectSource parsedAspect)
                ? parsedAspect
                : AspectSource.Custom;
            HidSizeScale scale = string.Equals(canvas.PalmHidSizeScale, "Isotropic",
                StringComparison.OrdinalIgnoreCase)
                ? HidSizeScale.Isotropic
                : HidSizeScale.Stretch;

            return new CalibrationResult
            {
                FollowSize = canvas.PalmFollowSize,
                LockPalmSize = canvas.PalmLockSize,
                SmoothJitter = canvas.PalmSmoothJitter,
                MultiTouchAsPalm = canvas.PalmMultiTouchEnabled,
                MultiTouchPalmMin = canvas.PalmMultiTouchMinimumContacts,
                PalmGroupWindowMs = canvas.PalmMultiTouchWindowMs,
                PalmGroupTol = canvas.PalmMultiTouchTolerance,
                PalmLimit = ((PalmLimit)Math.Clamp(canvas.PalmSizeLimit, 0, 2)).ToString(),
                AreaThresholdEnabled = canvas.PalmAreaDetectionEnabled,
                PalmPressureEnabled = canvas.PalmPressureEnabled,
                PalmPressureThreshold = canvas.PalmPressureThreshold,
                PalmNormMax = canvas.PalmPressureMaxGain,
                WritingUsesPressure = false,
                WritingPressureThreshold = 0.5,
                WritingNormMax = 2,
                WritingFollowSize = false,
                KTrim = canvas.PalmSizeMultiplier,
                EraserShape = canvas.EraserShapeType == 0 ? "Circle" : "Rectangle",
                AspectSource = aspect.ToString(),
                AspectW = canvas.PalmAspectW > 0 ? canvas.PalmAspectW : 9,
                AspectH = canvas.PalmAspectH > 0 ? canvas.PalmAspectH : 14,
                HidSizeScale = scale.ToString(),
            };
        }

        private void SaveAdvancedSettings()
        {
            var settings = SettingsManager.Settings;
            if (settings?.Canvas == null || AdvancedPreviewPage == null) return;

            var engine = AdvancedPreviewPage.Engine;
            var snapshot = AdvancedPreviewPage.CurrentSettings;
            var canvas = settings.Canvas;

            canvas.PalmMultiTouchEnabled = engine.MultiTouchAsPalm;
            canvas.PalmMultiTouchMinimumContacts = Math.Clamp(engine.MultiTouchPalmMin, 2, 5);
            canvas.PalmMultiTouchWindowMs = Math.Clamp(engine.PalmGroupWindowMs, 0, 1000);
            canvas.PalmMultiTouchTolerance = Math.Clamp(engine.PalmGroupTol, 1, 2);
            canvas.PalmFollowSize = engine.FollowSize;
            canvas.PalmLockSize = engine.LockPalmSize;
            canvas.PalmSmoothJitter = engine.SmoothJitter;
            canvas.PalmPressureEnabled = engine.PalmPressureEnabled;
            canvas.PalmPressureThreshold = Math.Clamp(engine.PalmPressureThreshold, 0, 1);
            canvas.PalmPressureMaxGain = Math.Clamp(engine.PalmNormMax, 1, 3);
            canvas.PalmSizeMultiplier = Math.Clamp(engine.KTrim, 0.5, 2);
            canvas.PalmSizeLimit = (int)engine.SizeLimit;
            canvas.PalmAreaDetectionEnabled = engine.AreaThresholdEnabled;
            canvas.EraserShapeType = engine.Shape == EraserShape.Circle ? 0 : 1;
            canvas.PalmAspectSource = engine.Aspect.ToString();
            canvas.PalmAspectW = snapshot.CustomAspectW > 0 ? snapshot.CustomAspectW : 9;
            canvas.PalmAspectH = snapshot.CustomAspectH > 0 ? snapshot.CustomAspectH : 14;
            canvas.PalmHidSizeScale = engine.SizeScale == HidSizeScale.Isotropic
                ? "Isotropic"
                : "Stretch";

            double fingerArea = engine.FingerContactAreaPx2;
            double palmArea = engine.PalmContactAreaPx2;
            if (palmArea > fingerArea && fingerArea >= 0)
            {
                double ratio = (engine.AreaThresholdPx2 - fingerArea) / (palmArea - fingerArea);
                canvas.PalmAreaThresholdRatio = Math.Clamp(ratio, 0, 1);
            }

            SettingsManager.SaveSettingsToFile();
            AdvancedPreviewPage.SavePathNotice = "已写入手掌擦配置";
        }

        private void OpenRawSizeOverrideWindow_Click(object sender, RoutedEventArgs e)
        {
            Ink_Canvas.Windows.RawSizeOverrideWindow.ShowOrActivate();
        }
    }
}
