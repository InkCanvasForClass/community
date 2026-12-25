using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas.Helpers;
using Vector4 = System.Numerics.Vector4;

namespace Ink_Canvas.Ink.Gpu
{
    internal static class GpuInkZoomDiagnostics
    {
        private static long _eventSequence;
        private static readonly ConcurrentDictionary<string, long> WarningTicks =
            new(StringComparer.Ordinal);
        private static readonly ConcurrentDictionary<string, long> TraceTicks =
            new(StringComparer.Ordinal);

        internal static void Trace(string phase, string details) =>
            LogHelper.WriteLogToFile(
                $"[ZoomDiag] evt={Interlocked.Increment(ref _eventSequence)} " +
                $"t={Environment.TickCount64} phase={phase} {details}",
                LogHelper.LogType.Trace);

        internal static void Warning(string phase, string details) =>
            LogHelper.WriteLogToFile(
                $"[ZoomDiag] evt={Interlocked.Increment(ref _eventSequence)} " +
                $"t={Environment.TickCount64} phase={phase} {details}",
                LogHelper.LogType.Warning);

        internal static void TraceThrottled(string key, string phase, string details, int intervalMs)
        {
            long now = Environment.TickCount64;
            long previous = TraceTicks.GetOrAdd(key, 0);
            if (previous != 0 && now - previous < intervalMs) return;
            if (!TraceTicks.TryUpdate(key, now, previous)) return;
            Trace(phase, details);
        }

        internal static void WarningThrottled(string key, string phase, string details, int intervalMs)
        {
            long now = Environment.TickCount64;
            long previous = WarningTicks.GetOrAdd(key, 0);
            if (previous != 0 && now - previous < intervalMs) return;
            if (!WarningTicks.TryUpdate(key, now, previous)) return;
            Warning(phase, details);
        }

        internal static bool ShouldTraceSample(long sample, int firstSamples = 4, int every = 8) =>
            sample <= firstSamples || (every > 0 && sample % every == 0);

        internal static long StartTiming() => Stopwatch.GetTimestamp();

        internal static double ElapsedMilliseconds(long startTimestamp) =>
            (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;

        internal static string Milliseconds(double milliseconds) =>
            milliseconds.ToString("F2", CultureInfo.InvariantCulture);

        internal static string Number(double value, string format = "F2") =>
            value.ToString(format, CultureInfo.InvariantCulture);

        internal static string Matrix(Matrix matrix)
        {
            double determinant = matrix.M11 * matrix.M22 - matrix.M12 * matrix.M21;
            double scale = Math.Sqrt(Math.Abs(determinant));
            double rotation = Math.Atan2(matrix.M12, matrix.M11) * 180.0 / Math.PI;
            return string.Create(CultureInfo.InvariantCulture,
                $"m=[{matrix.M11:F5},{matrix.M12:F5},{matrix.M21:F5},{matrix.M22:F5}," +
                $"tx={matrix.OffsetX:F2},ty={matrix.OffsetY:F2}] " +
                $"scale={scale:F4} rot={rotation:F2}deg det={determinant:F6}");
        }

        internal static string Point(Point point) => string.Create(CultureInfo.InvariantCulture,
            $"({point.X:F1},{point.Y:F1})");

        internal static string Vector(Vector vector) => string.Create(CultureInfo.InvariantCulture,
            $"({vector.X:F4},{vector.Y:F4})");

        internal static string Vector4(Vector4 vector) => string.Create(CultureInfo.InvariantCulture,
            $"({vector.X:F5},{vector.Y:F5},{vector.Z:F2},{vector.W:F2})");

        internal static string Rect(Rect rect) => rect.IsEmpty
            ? "empty"
            : string.Create(CultureInfo.InvariantCulture,
                $"({rect.X:F1},{rect.Y:F1},{rect.Width:F1},{rect.Height:F1})");

        internal static string Bitmap(BitmapSource bitmap) => bitmap == null
            ? "null"
            : string.Create(CultureInfo.InvariantCulture,
                $"{bitmap.PixelWidth}x{bitmap.PixelHeight}@{bitmap.DpiX:F0}dpi");
    }
}
