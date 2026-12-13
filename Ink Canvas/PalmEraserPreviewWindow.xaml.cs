using Ink_Canvas.PalmEraserPreview;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Ink_Canvas
{
    /// <summary>
    /// 承载 TouchSuite 原版 EraserPreviewPage 的宿主窗口：
    /// 负责把当前校准/设置灌进引擎、把 WPF 触摸样本喂给预览页，
    /// 以及把用户在预览页调好的参数写回 Ink Canvas 设置。
    /// </summary>
    public partial class PalmEraserPreviewWindow : Window
    {
        private TouchInput _touchInput;
        private double _scaleX = 1;
        private double _scaleY = 1;

        public PalmEraserPreviewWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closed += OnClosed;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            var settings = SettingsManager.Settings;
            if (settings?.Canvas == null) return;

            var dpi = VisualTreeHelper.GetDpi(this);
            _scaleX = dpi.DpiScaleX > 0 ? dpi.DpiScaleX : 1;
            _scaleY = dpi.DpiScaleY > 0 ? dpi.DpiScaleY : 1;

            var record = settings.Advanced?.TouchCalibration;
            double sizeAdjustment = Math.Sqrt(Math.Clamp(record?.SizeAdjustment ?? 1, 0.5, 2));
            double palmWidthDip = (record?.OutlineWidth ?? 0) * sizeAdjustment;
            double palmHeightDip = (record?.OutlineHeight ?? 0) * sizeAdjustment;
            if (palmWidthDip <= 0 || palmHeightDip <= 0)
            {
                palmWidthDip = 120;
                palmHeightDip = 120;
            }
            var wpfMeasurement = record?.ResolveMeasurement("WPF");
            var rawMeasurement = record?.ResolveMeasurement("Raw");

            int screenWidth = 0, screenHeight = 0;
            try
            {
                var screen = System.Windows.Forms.Screen.FromHandle(new WindowInteropHelper(this).Handle);
                screenWidth = screen.Bounds.Width;
                screenHeight = screen.Bounds.Height;
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(ex);
            }

            PreviewPage.Setup(
                _scaleX, _scaleY,
                palmWidthDip * _scaleX, palmHeightDip * _scaleY,
                (wpfMeasurement?.PalmArea ?? 0) * _scaleX * _scaleY,
                (wpfMeasurement?.FingerArea ?? 0) * _scaleX * _scaleY,
                (rawMeasurement?.PalmArea ?? 0) * _scaleX * _scaleY,
                (rawMeasurement?.FingerArea ?? 0) * _scaleX * _scaleY,
                0.5, 0.5,
                screenWidth, screenHeight);

            PreviewPage.ApplySettings(BuildResult(settings));
            PreviewPage.SyncSourceSelection(SourceMode.Auto);
            PreviewPage.SetHidDevices(new List<(string Key, string Label)>());
            PreviewPage.SyncHidDevice(string.Empty);
            PreviewPage.SavePathNotice = "保存后写入 Ink Canvas 设置";
            PreviewPage.SaveRequested += OnSaveRequested;
            PalmEraserPreviewBridge.Sample += OnRawSample;

            _touchInput = new TouchInput();
            _touchInput.Sample += sample => PreviewPage.SubmitSample(sample);
            _touchInput.AttachFallback(PreviewPage.HostElement);
        }

        private void OnRawSample(TouchSample sample)
        {
            PreviewPage.SubmitSample(sample);
        }

        private void OnClosed(object sender, EventArgs e)
        {
            PalmEraserPreviewBridge.Sample -= OnRawSample;
            PreviewPage.SaveRequested -= OnSaveRequested;
            _touchInput?.Dispose();
            _touchInput = null;
        }

        private static CalibrationResult BuildResult(Settings settings)
        {
            var canvas = settings.Canvas;
            return new CalibrationResult
            {
                FollowSize = canvas.PalmFollowSize,
                LockPalmSize = canvas.PalmLockSize,
                SmoothJitter = true,
                MultiTouchAsPalm = canvas.PalmMultiTouchEnabled,
                MultiTouchPalmMin = canvas.PalmMultiTouchMinimumContacts,
                PalmGroupWindowMs = canvas.PalmMultiTouchWindowMs,
                PalmGroupTol = canvas.PalmMultiTouchTolerance,
                PalmLimit = ((PalmLimit)Math.Clamp(canvas.PalmSizeLimit, 0, 2)).ToString(),
                AreaThresholdEnabled = canvas.PalmAreaDetectionEnabled,
                PalmPressureEnabled = canvas.PalmPressureEnabled,
                PalmPressureThreshold = canvas.PalmPressureThreshold,
                PalmNormMax = canvas.PalmPressureMaxGain,
                WritingUsesPressure = true,
                WritingPressureThreshold = 0.5,
                WritingNormMax = 2,
                WritingFollowSize = false,
                KTrim = canvas.PalmSizeMultiplier,
                EraserShape = canvas.EraserShapeType == 0 ? "Circle" : "Rectangle",
                AspectSource = "Contact"
            };
        }

        private void OnSaveRequested()
        {
            var settings = SettingsManager.Settings;
            if (settings?.Canvas == null) return;

            var engine = PreviewPage.Engine;
            var canvas = settings.Canvas;

            canvas.PalmMultiTouchEnabled = engine.MultiTouchAsPalm;
            canvas.PalmMultiTouchMinimumContacts = Math.Clamp(engine.MultiTouchPalmMin, 2, 5);
            canvas.PalmMultiTouchWindowMs = Math.Clamp(engine.PalmGroupWindowMs, 0, 1000);
            canvas.PalmMultiTouchTolerance = Math.Clamp(engine.PalmGroupTol, 1, 2);
            canvas.PalmFollowSize = engine.FollowSize;
            canvas.PalmLockSize = engine.LockPalmSize;
            canvas.PalmPressureEnabled = engine.PalmPressureEnabled;
            canvas.PalmPressureThreshold = Math.Clamp(engine.PalmPressureThreshold, 0, 1);
            canvas.PalmPressureMaxGain = Math.Clamp(engine.PalmNormMax, 1, 3);
            canvas.PalmSizeMultiplier = Math.Clamp(engine.KTrim, 0.5, 2);
            canvas.PalmSizeLimit = (int)engine.SizeLimit;
            canvas.PalmAreaDetectionEnabled = engine.AreaThresholdEnabled;
            canvas.EraserShapeType = engine.Shape == EraserShape.Circle ? 0 : 1;

            double fingerArea = engine.FingerContactAreaPx2;
            double palmArea = engine.PalmContactAreaPx2;
            if (palmArea > fingerArea && fingerArea >= 0)
            {
                double ratio = (engine.AreaThresholdPx2 - fingerArea) / (palmArea - fingerArea);
                canvas.PalmAreaThresholdRatio = Math.Clamp(ratio, 0, 1);
            }

            SettingsManager.SaveSettingsToFile();
            PreviewPage.SavePathNotice = "已写入 Ink Canvas 设置";
        }
    }
}
