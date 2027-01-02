using System;

namespace Ink_Canvas
{
    /// <summary>
    /// 抬笔前的湿墨呈现方式。输入来源与干墨呈现由独立配置决定。
    /// </summary>
    public enum WetInkBackend
    {
        WpfInkCanvas = 0,
        WpfCustom = 1,
        WinRtInk = 2
    }

    /// <summary>
    /// 湿墨后端为 WinRT 时激光笔的呈现方式。WinRT InkPresenter 不支持激光笔，
    /// 因此只能回退到 WPF InkCanvas 原生湿墨，或使用应用的三层霓虹自绘。
    /// </summary>
    public enum WinRtLaserWetBackend
    {
        SelfDrawn = 0,
        WpfInkCanvas = 1
    }

    /// <summary>
    /// 用户选择的输入来源。WmPointer 只作为 WinRT 后端的有效运行时来源出现。
    /// </summary>
    public enum InkInputProvider
    {
        Wpf = 0,
        RawInput = 1,
        WmPointer = 2
    }

    /// <summary>
    /// 干墨的最终呈现后端。请求值与实际运行值分离，不可用时可自动降级。
    /// </summary>
    public enum DryInkPresentationBackend
    {
        Auto = 0,
        DirectComposition = 1,
        HwndSwapChain = 2,
        LayeredWindow = 3,
        WpfFallback = 4
    }

    internal readonly struct InkWetInkRoute
    {
        public InkWetInkRoute(
            WetInkBackend requestedBackend,
            InkInputProvider requestedInputProvider,
            WetInkBackend effectiveBackend,
            InkInputProvider effectiveInputProvider,
            string fallbackReason)
        {
            RequestedBackend = requestedBackend;
            RequestedInputProvider = requestedInputProvider;
            EffectiveBackend = effectiveBackend;
            EffectiveInputProvider = effectiveInputProvider;
            FallbackReason = fallbackReason ?? string.Empty;
        }

        public WetInkBackend RequestedBackend { get; }
        public InkInputProvider RequestedInputProvider { get; }
        public WetInkBackend EffectiveBackend { get; }
        public InkInputProvider EffectiveInputProvider { get; }
        public string FallbackReason { get; }

        public bool HasFallback => !string.IsNullOrEmpty(FallbackReason);
        public bool UsesWpfInkCanvas =>
            EffectiveBackend == WetInkBackend.WpfInkCanvas
            && EffectiveInputProvider == InkInputProvider.Wpf;
        public bool UsesWpfCustomWetInk =>
            EffectiveBackend == WetInkBackend.WpfCustom
            && EffectiveInputProvider != InkInputProvider.WmPointer;
        public bool UsesWinRtInk =>
            EffectiveBackend == WetInkBackend.WinRtInk
            && EffectiveInputProvider == InkInputProvider.WmPointer;
    }

    internal static class InkWetInkRouteResolver
    {
        internal static bool ResolveRealtimeSmoothing(Settings settings)
        {
            if (settings?.RealtimeInk?.HasExplicitSmoothing == true)
                return settings.RealtimeInk.SmoothingEnabled;
            return settings?.Input?.RawInputRealtimeSmoothing == true;
        }

        internal static bool ResolveRealtimePrediction(Settings settings)
        {
            if (settings?.RealtimeInk?.HasExplicitPrediction == true)
                return settings.RealtimeInk.PredictionEnabled;
            return settings?.Input?.RawInputRealtimePrediction == true;
        }

        internal static bool ResolveMultithreadedRealtimeRendering(Settings settings)
        {
            if (settings?.RealtimeInk?.HasExplicitMultithreaded == true)
                return settings.RealtimeInk.MultithreadedRendering;
            return settings?.Advanced?.IsMultithreadedInkEnabled == true;
        }

        internal static InkInputProvider GetRequestedInputProvider(Settings settings)
        {
            var input = settings?.Input;
            if (input?.InputProvider is InkInputProvider.Wpf or InkInputProvider.RawInput)
                return input.InputProvider.Value;
            return input?.UseRawInputStack == false
                ? InkInputProvider.Wpf
                : InkInputProvider.RawInput;
        }

        internal static WetInkBackend GetRequestedWetInkBackend(Settings settings)
        {
            var canvas = settings?.Canvas;
            if (canvas?.WetInkBackend is WetInkBackend explicitBackend)
                return explicitBackend;

            if (canvas?.UseWinRTInk == true)
                return WetInkBackend.WinRtInk;

            if (GetRequestedInputProvider(settings) == InkInputProvider.RawInput)
                return WetInkBackend.WpfCustom;

            return IsLegacyRealtimeBrushTipEnabled(canvas)
                ? WetInkBackend.WpfCustom
                : WetInkBackend.WpfInkCanvas;
        }

        internal static InkWetInkRoute Resolve(Settings settings, bool winRtRuntimeAvailable)
        {
            var requestedBackend = GetRequestedWetInkBackend(settings);
            var requestedInput = GetRequestedInputProvider(settings);

            if (requestedBackend == WetInkBackend.WinRtInk)
            {
                if (winRtRuntimeAvailable)
                {
                    return new InkWetInkRoute(
                        requestedBackend,
                        requestedInput,
                        WetInkBackend.WinRtInk,
                        InkInputProvider.WmPointer,
                        string.Empty);
                }

                var fallbackBackend = requestedInput == InkInputProvider.RawInput
                    ? WetInkBackend.WpfCustom
                    : WetInkBackend.WpfInkCanvas;
                return new InkWetInkRoute(
                    requestedBackend,
                    requestedInput,
                    fallbackBackend,
                    requestedInput,
                    "WinRT InkPresenter/DComp 当前不可用");
            }

            if (requestedBackend == WetInkBackend.WpfInkCanvas
                && requestedInput == InkInputProvider.RawInput)
            {
                return new InkWetInkRoute(
                    requestedBackend,
                    requestedInput,
                    WetInkBackend.WpfCustom,
                    InkInputProvider.RawInput,
                    "RawInput 无法直接驱动 InkCanvas 原生湿墨，改用 WPF 自绘湿墨");
            }

            return new InkWetInkRoute(
                requestedBackend,
                requestedInput,
                requestedBackend,
                requestedInput,
                string.Empty);
        }

        internal static DryInkPresentationBackend ResolveDryInkPresenter(
            DryInkPresentationBackend requested,
            bool directCompositionAvailable,
            bool nativeWindowAvailable)
        {
            if (requested == DryInkPresentationBackend.WpfFallback)
                return DryInkPresentationBackend.WpfFallback;

            if (requested == DryInkPresentationBackend.DirectComposition)
            {
                return directCompositionAvailable
                    ? DryInkPresentationBackend.DirectComposition
                    : nativeWindowAvailable
                        ? DryInkPresentationBackend.HwndSwapChain
                        : DryInkPresentationBackend.WpfFallback;
            }

            if (requested == DryInkPresentationBackend.HwndSwapChain
                || requested == DryInkPresentationBackend.LayeredWindow)
            {
                return nativeWindowAvailable
                    ? requested
                    : DryInkPresentationBackend.WpfFallback;
            }

            if (directCompositionAvailable)
                return DryInkPresentationBackend.DirectComposition;
            return nativeWindowAvailable
                ? DryInkPresentationBackend.HwndSwapChain
                : DryInkPresentationBackend.WpfFallback;
        }

        private static bool IsLegacyRealtimeBrushTipEnabled(Canvas canvas)
        {
            if (canvas == null) return false;
            return canvas.PointerBrushTipMode == 0
                   && canvas.InkStyle != 2
                   && !canvas.DisablePressure;
        }
    }
}
