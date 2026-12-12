using System;
using System.Collections.Generic;

namespace Ink_Canvas.Ink
{
    public sealed class TouchCalibrationEnvironment
    {
        public string Source { get; set; }
        public string Display { get; set; }
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }
        public double DpiX { get; set; }
        public double DpiY { get; set; }

        public bool IsValid() => (Source == "Pointer" || Source == "WPF" || Source == "Raw")
            && !string.IsNullOrWhiteSpace(Display) && PixelWidth > 0 && PixelHeight > 0
            && TouchCalibrationRecord.Positive(DpiX) && TouchCalibrationRecord.Positive(DpiY);

        public bool Matches(TouchCalibrationEnvironment other) => IsValid() && other != null && other.IsValid()
            && Source == other.Source && Display == other.Display
            && PixelWidth == other.PixelWidth && PixelHeight == other.PixelHeight
            && Math.Abs(DpiX - other.DpiX) < 0.001 && Math.Abs(DpiY - other.DpiY) < 0.001;
    }

    /// <summary>
    /// 单一输入来源下的面积测量结果。WPF 触摸栈与 RawInput 栈上报的接触尺寸比例不同，
    /// 因此同一次校准会分别记录两份 measurement，运行时按当前实际输入来源选择。
    /// </summary>
    public sealed class TouchCalibrationMeasurement
    {
        public string Source { get; set; }
        public TouchCalibrationEnvironment Environment { get; set; }
        public double FingerArea { get; set; }
        public double PalmArea { get; set; }
        public double AreaMultiplier { get; set; }

        public bool HasAreas => TouchCalibrationRecord.Positive(FingerArea)
            && TouchCalibrationRecord.Positive(PalmArea) && PalmArea > FingerArea
            && TouchCalibrationRecord.Positive(AreaMultiplier);

        public bool IsValid(double outlineWidth, double outlineHeight) => HasAreas
            && Environment?.IsValid() == true
            && (string.IsNullOrEmpty(Source) || Source == Environment.Source)
            && Math.Abs(AreaMultiplier - outlineWidth * outlineHeight / PalmArea)
                <= Math.Max(AreaMultiplier * 0.000001, 0.000001);
    }

    public sealed class TouchCalibrationRecord
    {
        public int Version { get; set; } = 1;
        public double FingerArea { get; set; }
        public double PalmArea { get; set; }
        public double OutlineWidth { get; set; }
        public double OutlineHeight { get; set; }
        public double AreaMultiplier { get; set; }
        public double SizeAdjustment { get; set; } = 1;
        // Missing fields in existing version-1 records retain the original area-based policy.
        public bool UsePointGrouping { get; set; }
        public int MinimumContacts { get; set; } = 3;
        public int WindowMilliseconds { get; set; } = 200;
        public double GroupTolerance { get; set; } = 1;
        public TouchCalibrationEnvironment Environment { get; set; }

        // Version 2: per-source measurements. Version-1 records synthesize one from the fields above.
        public List<TouchCalibrationMeasurement> Measurements { get; set; }

        public static bool Positive(double value) => double.IsFinite(value) && value > 0;

        /// <summary>按来源取 measurement；v1 旧记录用顶层字段合成，不做跨来源回退。</summary>
        public TouchCalibrationMeasurement GetMeasurement(string source)
        {
            if (!string.IsNullOrWhiteSpace(source) && Measurements != null)
            {
                foreach (var measurement in Measurements)
                {
                    if (measurement == null || measurement.Source != source) continue;
                    if (measurement.IsValid(OutlineWidth, OutlineHeight)) return measurement;
                }
            }

            if (Version < 2 && Environment?.Source == source)
                return CreateLegacyMeasurement();
            return null;
        }

        /// <summary>运行时解析测量：优先当前来源，缺失时回退 WPF（v1 记录也只可能是 WPF）。</summary>
        public TouchCalibrationMeasurement ResolveMeasurement(string source)
        {
            var measurement = GetMeasurement(source);
            if (measurement != null) return measurement;
            if (source != "WPF" && source != null) measurement = GetMeasurement("WPF");
            return measurement ?? (Version < 2 ? CreateLegacyMeasurement() : null);
        }

        private TouchCalibrationMeasurement CreateLegacyMeasurement()
        {
            var measurement = new TouchCalibrationMeasurement
            {
                Source = Environment?.Source,
                Environment = Environment,
                FingerArea = FingerArea,
                PalmArea = PalmArea,
                AreaMultiplier = AreaMultiplier
            };
            return measurement.IsValid(OutlineWidth, OutlineHeight) ? measurement : null;
        }

        private bool HasValidMeasurement()
        {
            if (Measurements != null)
            {
                foreach (var measurement in Measurements)
                    if (measurement?.IsValid(OutlineWidth, OutlineHeight) == true) return true;
            }
            return CreateLegacyMeasurement() != null;
        }

        public bool IsValid() => (Version == 1 || Version == 2) && Environment?.IsValid() == true
            && Positive(OutlineWidth) && OutlineWidth <= 4096 && Positive(OutlineHeight) && OutlineHeight <= 4096
            && SizeAdjustment >= 0.5 && SizeAdjustment <= 2
            && MinimumContacts >= 2 && MinimumContacts <= 5
            && WindowMilliseconds >= 0 && WindowMilliseconds <= 1000
            && GroupTolerance >= 1 && GroupTolerance <= 2
            && (UsePointGrouping || HasValidMeasurement());
    }

    internal static class TouchCalibrationPolicy
    {
        public static bool TryResolve(TouchCalibrationRecord record, TouchCalibrationEnvironment environment,
            int sensitivity, out double thresholdWidth, out double sizeFactor)
        {
            thresholdWidth = sizeFactor = 0;
            if (record?.IsValid() != true || record.UsePointGrouping || environment?.IsValid() != true) return false;
            var measurement = record.GetMeasurement(environment.Source);
            if (measurement == null || !measurement.Environment.Matches(environment)) return false;
            return TryResolve(measurement, record.SizeAdjustment, sensitivity, out thresholdWidth, out sizeFactor);
        }

        public static bool TryResolve(TouchCalibrationMeasurement measurement, double sizeAdjustment,
            int sensitivity, out double thresholdWidth, out double sizeFactor)
        {
            thresholdWidth = sizeFactor = 0;
            if (measurement?.HasAreas != true) return false;
            double fraction = sensitivity == 0 ? 0.65 : sensitivity == 1 ? 0.5 : 0.35;
            thresholdWidth = Math.Sqrt(measurement.FingerArea
                + (measurement.PalmArea - measurement.FingerArea) * fraction);
            sizeFactor = Math.Sqrt(measurement.AreaMultiplier * Math.Clamp(sizeAdjustment, 0.5, 2.0));
            return true;
        }

        public static double PixelsToDip(double pixels, double dpiScale) =>
            TouchCalibrationRecord.Positive(pixels) && TouchCalibrationRecord.Positive(dpiScale) ? pixels / dpiScale : 0;
    }
}
