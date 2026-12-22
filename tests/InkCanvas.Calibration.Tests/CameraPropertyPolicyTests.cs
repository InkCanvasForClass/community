using System;
using Ink_Canvas.Helpers;

namespace InkCanvas.Calibration.Tests
{
    internal static class CameraPropertyPolicyTests
    {
        public static void RunAll()
        {
            Run(nameof(DefaultImageControlsWriteManualHardwareDefaults),
                DefaultImageControlsWriteManualHardwareDefaults);
            Run(nameof(DefaultControlPropertiesRestoreAuto),
                DefaultControlPropertiesRestoreAuto);
            Run(nameof(NonZeroValuesUseManualAndInterpolate),
                NonZeroValuesUseManualAndInterpolate);
            Run(nameof(MissingAutoSupportFallsBackToManualDefault),
                MissingAutoSupportFallsBackToManualDefault);
        }

        private static void DefaultImageControlsWriteManualHardwareDefaults()
        {
            foreach (var property in new[]
                     {
                         BoothCameraProperty.Brightness,
                         BoothCameraProperty.Contrast,
                         BoothCameraProperty.Saturation
                     })
            {
                var state = State(defaultValue: 7, supportsAuto: true, normalizedValue: 0);
                Check(DirectShowCameraService.TryBuildCameraHardwareWrite(property, state, out var write),
                    $"{property} write was not built");
                Check(write.IsVideoProcAmp, $"{property} should use IAMVideoProcAmp");
                Check(!write.UseAuto, $"{property} default must stay Manual even when driver exposes Auto");
                Check(write.HardwareValue == 7, $"{property} did not use hardware default");
            }
        }

        private static void DefaultControlPropertiesRestoreAuto()
        {
            foreach (var property in new[]
                     {
                         BoothCameraProperty.Exposure,
                         BoothCameraProperty.Focus,
                         BoothCameraProperty.Gain,
                         BoothCameraProperty.WhiteBalance
                     })
            {
                var state = State(defaultValue: -6, supportsAuto: true, normalizedValue: 0);
                Check(DirectShowCameraService.TryBuildCameraHardwareWrite(property, state, out var write),
                    $"{property} write was not built");
                Check(write.UseAuto, $"{property} default should restore Auto");
                Check(write.HardwareValue == -6, $"{property} Auto fallback value was not hardware default");
            }
        }

        private static void NonZeroValuesUseManualAndInterpolate()
        {
            var positive = State(defaultValue: 10, supportsAuto: true, normalizedValue: 50);
            positive.HwMin = 0;
            positive.HwMax = 20;
            Check(DirectShowCameraService.TryBuildCameraHardwareWrite(
                    BoothCameraProperty.Brightness, positive, out var positiveWrite),
                "positive brightness write was not built");
            Check(!positiveWrite.UseAuto, "non-zero value must switch to Manual");
            Check(positiveWrite.HardwareValue == 15,
                $"expected midpoint 15, got {positiveWrite.HardwareValue}");

            var negative = State(defaultValue: 10, supportsAuto: true, normalizedValue: -50);
            negative.HwMin = 0;
            negative.HwMax = 20;
            Check(DirectShowCameraService.TryBuildCameraHardwareWrite(
                    BoothCameraProperty.Brightness, negative, out var negativeWrite),
                "negative brightness write was not built");
            Check(!negativeWrite.UseAuto, "negative value must switch to Manual");
            Check(negativeWrite.HardwareValue == 5,
                $"expected lower midpoint 5, got {negativeWrite.HardwareValue}");
        }

        private static void MissingAutoSupportFallsBackToManualDefault()
        {
            var state = State(defaultValue: -7, supportsAuto: false, normalizedValue: 0);
            Check(DirectShowCameraService.TryBuildCameraHardwareWrite(
                    BoothCameraProperty.Exposure, state, out var write),
                "exposure fallback write was not built");
            Check(!write.UseAuto, "driver without Auto support must receive Manual");
            Check(write.HardwareValue == -7, "fallback did not preserve hardware default");
        }

        private static CameraPropState State(int defaultValue, bool supportsAuto, int normalizedValue)
            => new CameraPropState
            {
                Supported = true,
                HwMin = defaultValue - 10,
                HwMax = defaultValue + 10,
                HwDefault = defaultValue,
                SupportsAuto = supportsAuto,
                NormalizedValue = normalizedValue
            };

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void Run(string name, Action test)
        {
            test();
            Console.WriteLine("PASS " + name);
        }
    }
}
