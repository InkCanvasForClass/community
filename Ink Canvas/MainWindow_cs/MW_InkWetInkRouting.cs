using Ink_Canvas.Helpers;
using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Input.StylusPlugIns;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private static readonly PropertyInfo InkCanvasDynamicRendererProperty =
            typeof(InkCanvas).GetProperty(
                "InternalDynamicRenderer",
                BindingFlags.Instance | BindingFlags.NonPublic);

        private bool _inkWetInkPipelineSyncInProgress;
        private bool _rawInputSuspendedByActiveWinRt;
        private ContainerVisual _wpfNativeWetHandoffVisual;
        private int _wpfNativeWetHandoffGeneration;
        private bool _wpfNativeWetHandoffRenderingHooked;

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

        internal bool UsesWpfInkCanvasNativeWetForCurrentTool
            => IsWpfNativeWetInkEffective
               || (penType == 2
                   && IsWinRtInkEffective
                   && Settings?.Canvas?.WinRtLaserWetBackend
                       == WinRtLaserWetBackend.WpfInkCanvas);

        internal bool IsRealtimeInkSmoothingEnabled
            => InkWetInkRouteResolver.ResolveRealtimeSmoothing(Settings);

        /// <summary>
        /// WPF InkCanvas native wet ink 与它的 WPF 干墨共用 FitToCurve。WPF 自绘湿墨
        /// 使用 RealtimeStrokeModeler，必须保持 FitToCurve 关闭以免二次拟合。
        /// </summary>
        internal void SyncNativeCurveSmoothing()
        {
            if (inkCanvas?.DefaultDrawingAttributes == null)
                return;

            bool useNativeCurve = UsesWpfInkCanvasNativeWetForCurrentTool
                                  && IsRealtimeInkSmoothingEnabled;
            if (inkCanvas.DefaultDrawingAttributes.FitToCurve != useNativeCurve)
                inkCanvas.DefaultDrawingAttributes.FitToCurve = useNativeCurve;
        }

        internal bool IsRealtimeInkPredictionEnabled
            => InkWetInkRouteResolver.ResolveRealtimePrediction(Settings);

        internal DryInkPresentationBackend RequestedDryInkPresenter
            => Settings?.Advanced?.DryInkPresenter ?? DryInkPresentationBackend.Auto;

        /// <summary>
        /// WPF's DynamicRenderer can keep its wet HostVisual over the newly committed dry stroke
        /// for one or more composition turns. For translucent highlighters that overlap darkens
        /// the stroke. Flush the dry frame first, then suppress the dynamic-renderer visual for
        /// exactly the render turn that presents the dry frame and restore it at Loaded priority.
        /// </summary>
        private void CompleteWpfNativeWetInkHandoff(Stroke stroke)
        {
            if (!UsesWpfInkCanvasNativeWetForCurrentTool || inkCanvas == null)
                return;
            var attributes = stroke?.DrawingAttributes;
            if (attributes == null
                || StrokeVisual.ResolveWetInkRenderColor(attributes).A >= 255)
                return;

            try
            {
                _gpuInkHost?.FlushPendingIfNotBatched();
                if (InkCanvasDynamicRendererProperty?.GetValue(inkCanvas) is DynamicRenderer renderer)
                    SuppressWpfNativeWetVisual(renderer.RootVisual as ContainerVisual);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[Ink] WPF 原生荧光笔湿墨同步收笔失败: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }

        private void SuppressWpfNativeWetVisual(ContainerVisual visual)
        {
            if (visual == null)
                return;

            _wpfNativeWetHandoffVisual = visual;
            _wpfNativeWetHandoffGeneration++;
            visual.Opacity = 0.0;

            if (!_wpfNativeWetHandoffRenderingHooked)
            {
                CompositionTarget.Rendering += OnWpfNativeWetHandoffRendering;
                _wpfNativeWetHandoffRenderingHooked = true;
            }
        }

        private void OnWpfNativeWetHandoffRendering(object sender, EventArgs e)
        {
            if (_wpfNativeWetHandoffRenderingHooked)
            {
                CompositionTarget.Rendering -= OnWpfNativeWetHandoffRendering;
                _wpfNativeWetHandoffRenderingHooked = false;
            }

            int generation = _wpfNativeWetHandoffGeneration;
            try
            {
                Dispatcher.BeginInvoke(
                    new Action(() => RestoreWpfNativeWetVisual(generation)),
                    DispatcherPriority.Loaded);
            }
            catch
            {
                if (generation == _wpfNativeWetHandoffGeneration)
                    RestoreWpfNativeWetVisual(generation);
            }
        }

        private void RestoreWpfNativeWetVisual(int generation)
        {
            if (generation != _wpfNativeWetHandoffGeneration)
                return;

            var visual = _wpfNativeWetHandoffVisual;
            _wpfNativeWetHandoffVisual = null;
            if (visual != null)
                visual.Opacity = 1.0;
        }

        private void DisposeWpfNativeWetInkHandoff()
        {
            if (_wpfNativeWetHandoffRenderingHooked)
            {
                CompositionTarget.Rendering -= OnWpfNativeWetHandoffRendering;
                _wpfNativeWetHandoffRenderingHooked = false;
            }
            _wpfNativeWetHandoffGeneration++;
            var visual = _wpfNativeWetHandoffVisual;
            _wpfNativeWetHandoffVisual = null;
            if (visual != null)
                visual.Opacity = 1.0;
        }
    }
}
