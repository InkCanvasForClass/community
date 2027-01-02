using System;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using Windows.Devices.Input;
using Windows.UI.Input.Inking;

namespace Ink_Canvas.Ink.WinRT
{
    /// <summary>
    /// Immutable per-start configuration: the physical-pixel presenter size plus the
    /// InkDrawingAttributes for wet rendering. The WPF DrawingAttributes twin is kept in
    /// WinRTStrokeStyleSnapshot for the dry commit.
    /// </summary>
    internal sealed class WinRTInkConfig
    {
        public WinRTInkConfig(
            float widthPx,
            float heightPx,
            WinRTStrokeStyleSnapshot style,
            double dpiScaleX,
            double dpiScaleY,
            System.Windows.Point canvasOriginDip,
            bool? allowHardwarePressure = null)
        {
            WidthPx = widthPx;
            HeightPx = heightPx;
            Style = style;
            DpiScaleX = dpiScaleX;
            DpiScaleY = dpiScaleY;
            CanvasOriginDip = canvasOriginDip;
            AllowHardwarePressure = allowHardwarePressure
                ?? (!style.IgnorePressure
                    && !style.IsHighlighter
                    && !style.TipRectangle
                    && !style.IsLaser
                    && style.PenPressureWidthMode == 0);
        }

        public float WidthPx { get; }
        public float HeightPx { get; }

        /// <summary>WPF DIP snapshot used to rebuild the dry WPF Stroke.</summary>
        public WinRTStrokeStyleSnapshot Style { get; }

        public double DpiScaleX { get; }
        public double DpiScaleY { get; }
        public System.Windows.Point CanvasOriginDip { get; }

        /// <summary>
        /// True when hardware stylus pressure should vary wet stroke width in WinRT InkPresenter.
        /// Highlighters, disabled-pressure mode, and simulated/fixed pen width modes keep this false.
        /// </summary>
        public bool AllowHardwarePressure { get; }

        /// <summary>
        /// Opacity applied to the DirectComposition wet-ink container visual so translucent pens
        /// and highlighters match D3D11 dry ink without DirectInk's broken transparent-backdrop
        /// DrawAsHighlighter multiply mode.
        /// </summary>
        public float WetOverlayOpacity => ComputeWetOverlayOpacity(Style);

        internal static float ComputeWetOverlayOpacity(WinRTStrokeStyleSnapshot style)
        {
            if (style.IsHighlighter && style.Color.A == 255)
                return 0.5f;
            return Math.Clamp(style.Color.A / 255f, 0f, 1f);
        }

        /// <summary>
        /// Resolves whether WinRT InkPresenter should ignore pressure for an incoming pointer.
        /// DirectInk multiplies stroke width by (0.25 + 1.5 * pressure) when IgnorePressure=false;
        /// touch digitizers that report pressure=0.0 would otherwise collapse wet ink to 0.25x
        /// thickness compared to WPF/RawInput.
        /// </summary>
        internal static bool ResolveWetIgnorePressure(
            WinRTInkConfig config,
            PointerDeviceType device,
            float rawPressure)
        {
            if (config == null)
                return true;

            var style = config.Style;
            if (style.IgnorePressure
                || style.IsHighlighter
                || style.TipRectangle
                || style.IsLaser
                || !config.AllowHardwarePressure)
                return true;

            if (device == PointerDeviceType.Pen)
                return false;

            if (device == PointerDeviceType.Touch
                && InkeysStrokeWidthEstimator.HasRealPressureVariation(rawPressure))
                return false;

            return true;
        }

        public InkDrawingAttributes ToInkDrawingAttributes(bool? ignorePressureOverride = null)
        {
            var style = Style;
            var defaultIgnorePressure = style.IgnorePressure
                || style.IsHighlighter
                || style.TipRectangle
                || style.IsLaser
                || !AllowHardwarePressure;
            var attributes = new InkDrawingAttributes
            {
                // WinRT InkPresenter ignores Color.A for normal pens and applies D2D darken/multiply
                // when DrawAsHighlighter=true (which renders anomalously on a transparent overlay).
                // Render opaque RGB here and composite translucency via WetInkOverlayWindow.SetVisualOpacity.
                Color = global::Windows.UI.Color.FromArgb(
                    255,
                    style.Color.R,
                    style.Color.G,
                    style.Color.B),
                // InkPresenter sizes are physical pixels.
                Size = new global::Windows.Foundation.Size(
                    (float)(style.WidthDip * DpiScaleX),
                    (float)(style.HeightDip * DpiScaleY)),
                PenTip = style.TipRectangle ? PenTipShape.Rectangle : PenTipShape.Circle,
                DrawAsHighlighter = false,
                IgnorePressure = ignorePressureOverride ?? defaultIgnorePressure,
                FitToCurve = style.FitToCurve
            };
            return attributes;
        }
    }
}
