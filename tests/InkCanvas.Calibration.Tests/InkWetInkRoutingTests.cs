using Ink_Canvas;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using Newtonsoft.Json;
using System;

namespace InkCanvas.Calibration.Tests
{
    internal static class InkWetInkRoutingTests
    {
        public static void RunAll()
        {
            var previous = SettingsManager.Settings;
            try
            {
                LegacyRawInputConfigurationInfersCustomWetInk();
                ExplicitCombinationsResolveIndependently();
                WinRtUsesWmPointerWithoutMutatingSavedInput();
                WinRtFallbackRestoresSavedInputRoute();
                MigrationPreservesIndependentChoices();
                JsonRoundTripsIndependentSettings();
                DryPresenterResolutionFallsBackWithoutDComp();
            }
            finally
            {
                SettingsManager.Settings = previous;
            }
        }

        private static void LegacyRawInputConfigurationInfersCustomWetInk()
        {
            var settings = new Settings();
            settings.Input.UseRawInputStack = true;

            var route = InkWetInkRouteResolver.Resolve(settings, winRtRuntimeAvailable: false);

            Check(route.RequestedBackend == WetInkBackend.WpfCustom,
                "legacy RawInput configuration must infer WPF custom wet ink");
            Check(route.EffectiveBackend == WetInkBackend.WpfCustom
                  && route.EffectiveInputProvider == InkInputProvider.RawInput,
                "legacy RawInput route mismatch");
        }

        private static void ExplicitCombinationsResolveIndependently()
        {
            var settings = new Settings();
            settings.Canvas.WetInkBackend = WetInkBackend.WpfInkCanvas;
            settings.Input.InputProvider = InkInputProvider.Wpf;

            var nativeRoute = InkWetInkRouteResolver.Resolve(settings, winRtRuntimeAvailable: true);
            Check(nativeRoute.UsesWpfInkCanvas && !nativeRoute.HasFallback,
                "WPF native backend with WPF input must stay native");

            settings.Canvas.WetInkBackend = WetInkBackend.WpfCustom;
            settings.Input.InputProvider = InkInputProvider.RawInput;
            var customRawRoute = InkWetInkRouteResolver.Resolve(settings, winRtRuntimeAvailable: true);
            Check(customRawRoute.UsesWpfCustomWetInk
                  && customRawRoute.EffectiveInputProvider == InkInputProvider.RawInput
                  && !customRawRoute.HasFallback,
                "WPF custom wet ink must support RawInput without WinRT");

            settings.Canvas.WetInkBackend = WetInkBackend.WpfInkCanvas;
            var promoted = InkWetInkRouteResolver.Resolve(settings, winRtRuntimeAvailable: false);
            Check(promoted.EffectiveBackend == WetInkBackend.WpfCustom
                  && promoted.HasFallback,
                "RawInput must promote requested WPF native wet ink to custom wet ink");
        }

        private static void WinRtUsesWmPointerWithoutMutatingSavedInput()
        {
            var settings = new Settings();
            settings.Input.InputProvider = InkInputProvider.RawInput;
            settings.Input.UseRawInputStack = true;
            settings.Canvas.WetInkBackend = WetInkBackend.WinRtInk;

            var route = InkWetInkRouteResolver.Resolve(settings, winRtRuntimeAvailable: true);

            Check(route.UsesWinRtInk
                  && route.EffectiveInputProvider == InkInputProvider.WmPointer,
                "WinRT must use WM_POINTER at runtime");
            Check(settings.Input.InputProvider == InkInputProvider.RawInput
                  && settings.Input.UseRawInputStack,
                "resolving WinRT must not overwrite the saved RawInput preference");
        }

        private static void WinRtFallbackRestoresSavedInputRoute()
        {
            var rawSettings = new Settings();
            rawSettings.Input.InputProvider = InkInputProvider.RawInput;
            rawSettings.Canvas.WetInkBackend = WetInkBackend.WinRtInk;
            var rawFallback = InkWetInkRouteResolver.Resolve(rawSettings, winRtRuntimeAvailable: false);
            Check(rawFallback.EffectiveBackend == WetInkBackend.WpfCustom
                  && rawFallback.EffectiveInputProvider == InkInputProvider.RawInput,
                "unavailable WinRT must fall back to RawInput + WPF custom wet ink");

            var wpfSettings = new Settings();
            wpfSettings.Input.InputProvider = InkInputProvider.Wpf;
            wpfSettings.Canvas.WetInkBackend = WetInkBackend.WinRtInk;
            var wpfFallback = InkWetInkRouteResolver.Resolve(wpfSettings, winRtRuntimeAvailable: false);
            Check(wpfFallback.EffectiveBackend == WetInkBackend.WpfInkCanvas
                  && wpfFallback.EffectiveInputProvider == InkInputProvider.Wpf,
                "unavailable WinRT with saved WPF input must fall back to WPF InkCanvas");
        }

        private static void MigrationPreservesIndependentChoices()
        {
            var settings = new Settings();
            settings.Input.UseRawInputStack = true;
            settings.Input.RawInputSuspendedForWinRTInk = true;
            settings.Input.RawInputRealtimeSmoothing = false;
            settings.Input.RawInputRealtimePrediction = true;
            settings.Advanced.IsMultithreadedInkEnabled = false;
            settings.Canvas.UseWinRTInk = true;
            SettingsManager.Settings = settings;

            Check(SettingsManager.MigrateInkWetInkArchitectureSettings(),
                "legacy wet ink settings should migrate once");
            Check(settings.Canvas.WetInkBackend == WetInkBackend.WinRtInk,
                "legacy UseWinRTInk did not migrate to WinRtInk backend");
            Check(settings.Input.InputProvider == InkInputProvider.RawInput,
                "legacy RawInput choice was not preserved as fallback provider");
            Check(!settings.Input.RawInputSuspendedForWinRTInk,
                "migration must remove the old WinRT/RawInput suspension coupling");
            Check(!settings.RealtimeInk.SmoothingEnabled
                  && settings.RealtimeInk.PredictionEnabled
                  && !settings.RealtimeInk.MultithreadedRendering,
                "migration did not copy legacy realtime ink options into the independent settings block");
            Check(!SettingsManager.MigrateInkWetInkArchitectureSettings(),
                "wet ink migration must be one-shot");
        }

        private static void JsonRoundTripsIndependentSettings()
        {
            var settings = new Settings();
            settings.Canvas.WetInkBackend = WetInkBackend.WpfCustom;
            settings.Canvas.WinRtLaserWetBackend = WinRtLaserWetBackend.WpfInkCanvas;
            settings.Input.InputProvider = InkInputProvider.Wpf;
            settings.Advanced.DryInkPresenter = DryInkPresentationBackend.HwndSwapChain;
            settings.RealtimeInk.SmoothingEnabled = false;
            settings.RealtimeInk.PredictionEnabled = true;
            settings.RealtimeInk.MultithreadedRendering = false;

            string json = JsonConvert.SerializeObject(settings);
            var restored = JsonConvert.DeserializeObject<Settings>(json);

            Check(restored.Canvas.WetInkBackend == WetInkBackend.WpfCustom,
                "wetInkBackend did not survive JSON round-trip");
            Check(restored.Canvas.WinRtLaserWetBackend == WinRtLaserWetBackend.WpfInkCanvas,
                "winRtLaserWetBackend did not survive JSON round-trip");
            Check(restored.Input.InputProvider == InkInputProvider.Wpf,
                "inputProvider did not survive JSON round-trip");
            Check(restored.Advanced.DryInkPresenter == DryInkPresentationBackend.HwndSwapChain,
                "dryInkPresenter did not survive JSON round-trip");
            Check(!restored.RealtimeInk.SmoothingEnabled
                  && restored.RealtimeInk.PredictionEnabled
                  && !restored.RealtimeInk.MultithreadedRendering,
                "independent realtime ink settings did not survive JSON round-trip");
        }

        private static void DryPresenterResolutionFallsBackWithoutDComp()
        {
            Check(InkWetInkRouteResolver.ResolveDryInkPresenter(
                      DryInkPresentationBackend.Auto,
                      directCompositionAvailable: false,
                      nativeWindowAvailable: true) == DryInkPresentationBackend.HwndSwapChain,
                "Auto without DComp must use native HWND swap chain when available");
            Check(InkWetInkRouteResolver.ResolveDryInkPresenter(
                      DryInkPresentationBackend.DirectComposition,
                      directCompositionAvailable: false,
                      nativeWindowAvailable: true) == DryInkPresentationBackend.HwndSwapChain,
                "requested DComp without DComp must fall back to native HWND swap chain");
            Check(InkWetInkRouteResolver.ResolveDryInkPresenter(
                      DryInkPresentationBackend.DirectComposition,
                      directCompositionAvailable: false,
                      nativeWindowAvailable: false) == DryInkPresentationBackend.WpfFallback,
                "no native presenters must fall back to WPF");
            Check(InkWetInkRouteResolver.ResolveDryInkPresenter(
                      DryInkPresentationBackend.LayeredWindow,
                      directCompositionAvailable: true,
                      nativeWindowAvailable: true) == DryInkPresentationBackend.LayeredWindow,
                "explicit layered presenter request must be preserved when native host exists");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }
    }
}
