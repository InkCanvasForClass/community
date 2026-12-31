using System;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace InkCanvas.ReleaseManager.Converters
{
    internal sealed class InverseBooleanToVisibilityConverter : IValueConverter
    {
        public object Convert(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture)
        {
            bool flag = value is bool boolean && boolean;
            return flag ? Visibility.Collapsed : Visibility.Visible;
        }

        public object ConvertBack(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    internal sealed class NullToVisibilityConverter : IValueConverter
    {
        public object Convert(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture)
        {
            bool hasValue = value != null && !(value is string text && string.IsNullOrWhiteSpace(text));
            bool inverse = string.Equals(
                parameter as string,
                "Inverse",
                StringComparison.OrdinalIgnoreCase);
            if (inverse)
                hasValue = !hasValue;
            return hasValue ? Visibility.Visible : Visibility.Collapsed;
        }

        public object ConvertBack(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }

    internal sealed class ToneBrushConverter : IValueConverter
    {
        private static readonly Color NeutralBackground = Color.FromRgb(238, 240, 236);
        private static readonly Color NeutralForeground = Color.FromRgb(89, 97, 91);
        private static readonly Color NeutralBorder = Color.FromRgb(212, 217, 211);
        private static readonly Color AccentBackground = Color.FromRgb(225, 244, 240);
        private static readonly Color AccentForeground = Color.FromRgb(15, 118, 110);
        private static readonly Color AccentBorder = Color.FromRgb(147, 211, 201);
        private static readonly Color InfoBackground = Color.FromRgb(231, 240, 251);
        private static readonly Color InfoForeground = Color.FromRgb(40, 90, 154);
        private static readonly Color InfoBorder = Color.FromRgb(167, 195, 230);
        private static readonly Color SuccessBackground = Color.FromRgb(221, 245, 231);
        private static readonly Color SuccessForeground = Color.FromRgb(22, 121, 75);
        private static readonly Color SuccessBorder = Color.FromRgb(157, 216, 184);
        private static readonly Color WarningBackground = Color.FromRgb(254, 243, 199);
        private static readonly Color WarningForeground = Color.FromRgb(146, 64, 14);
        private static readonly Color WarningBorder = Color.FromRgb(236, 197, 116);
        private static readonly Color DangerBackground = Color.FromRgb(254, 228, 226);
        private static readonly Color DangerForeground = Color.FromRgb(180, 35, 24);
        private static readonly Color DangerBorder = Color.FromRgb(235, 169, 162);
        private static readonly Color Neutral2Background = Color.FromRgb(240, 241, 244);
        private static readonly Color Neutral2Foreground = Color.FromRgb(94, 101, 114);
        private static readonly Color Neutral2Border = Color.FromRgb(207, 211, 220);

        public object Convert(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture)
        {
            string tone = (value as string ?? string.Empty).Trim().ToLowerInvariant();
            string kind = (parameter as string ?? "Foreground").ToLowerInvariant();
            (Color bg, Color fg, Color border) = tone switch
            {
                "success" or "stable" or "published" or "success-completed" => (
                    SuccessBackground, SuccessForeground, SuccessBorder),
                "accent" or "preview" or "update" => (
                    AccentBackground, AccentForeground, AccentBorder),
                "info" or "queued" or "optional" or "recommended" => (
                    InfoBackground, InfoForeground, InfoBorder),
                "warning" or "beta" or "required" or "draft" or "in_progress" or "running" => (
                    WarningBackground, WarningForeground, WarningBorder),
                "danger" or "critical" or "failure" or "expired" or "invalid" => (
                    DangerBackground, DangerForeground, DangerBorder),
                "alias" or "cancelled" or "skipped" or "neutral2" => (
                    Neutral2Background, Neutral2Foreground, Neutral2Border),
                _ => (NeutralBackground, NeutralForeground, NeutralBorder)
            };
            Color selected = kind switch
            {
                "background" or "bg" => bg,
                "border" => border,
                _ => fg
            };
            var brush = new SolidColorBrush(selected);
            brush.Freeze();
            return brush;
        }

        public object ConvertBack(
            object value,
            Type targetType,
            object parameter,
            CultureInfo culture)
        {
            return Binding.DoNothing;
        }
    }
}
