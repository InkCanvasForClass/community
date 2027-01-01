using Ink_Canvas.Helpers;
using System;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private bool _inkWetInkPipelineSyncInProgress;
        private bool _rawInputSuspendedByActiveWinRt;

        internal static bool IsWinRtInkPlatformSupported =>
            Environment.OSVersion.Version >= new Version(6, 2);

        internal bool IsWinRtInkRuntimeAvailable =>
            IsWinRtInkPlatformSupported && !_winRTInkDisabled;

        internal InkWetInkRoute ResolveCurrentInkWetInkRoute()
            => InkWetInkRouteResolver.Resolve(Settings, IsWinRtInkRuntimeAvailable);

        internal bool IsWinRtInkRequested
            => InkWetInkRouteResolver.GetRequestedWetInkBackend(Settings) == WetInkBackend.WinRtInk;

        internal bool IsWinRtInkEffective => ResolveCurrentInkWetInkRoute().UsesWinRtInk;

        internal bool IsWpfCustomWetInkEffective
            => ResolveCurrentInkWetInkRoute().UsesWpfCustomWetInk;

        internal bool IsWpfNativeWetInkEffective
            => ResolveCurrentInkWetInkRoute().UsesWpfInkCanvas;

        internal bool IsRealtimeInkSmoothingEnabled
            => InkWetInkRouteResolver.ResolveRealtimeSmoothing(Settings);

        internal bool IsRealtimeInkPredictionEnabled
            => InkWetInkRouteResolver.ResolveRealtimePrediction(Settings);

        internal DryInkPresentationBackend RequestedDryInkPresenter
            => Settings?.Advanced?.DryInkPresenter ?? DryInkPresentationBackend.Auto;
    }
}
