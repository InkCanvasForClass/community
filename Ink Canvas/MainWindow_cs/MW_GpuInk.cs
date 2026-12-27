using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using System;
using System.Collections.Generic;
using System.Windows.Ink;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private GpuInkCanvasHost _gpuInkHost;
        private bool _gpuInkInitAttempted;
        private string _gpuInkInitFailureReason;
        private bool _dcompLiveInkWpfSuppressed;

        internal bool IsGpuInkActive => _gpuInkHost?.IsActive == true;

        internal string DescribeGpuInkState()
        {
            if (_gpuInkHost != null)
                return _gpuInkHost.DescribeHudStatus();
            if (!_gpuInkInitAttempted)
                return "未初始化";
            return string.IsNullOrWhiteSpace(_gpuInkInitFailureReason)
                ? "未启用 · 已回退 WPF"
                : $"未启用({_gpuInkInitFailureReason}) · 已回退 WPF";
        }

        private void InitializeGpuInkHost()
        {
            if (_gpuInkHost != null || inkCanvas == null) return;
            _gpuInkInitAttempted = true;
            _gpuInkHost = GpuInkCanvasHost.TryAttach(inkCanvas);
            if (_gpuInkHost != null)
            {
                _gpuInkInitFailureReason = null;
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 已启用 D3D11 GPU 墨迹渲染器 (hardware={_gpuInkHost.IsHardware}, " +
                    $"dcompPreferred={_gpuInkHost.UsesDirectCompositionLayout}, " +
                    $"d3dImage={_gpuInkHost.UsingD3DImage})",
                    LogHelper.LogType.Info);
            }
            else
            {
                _gpuInkInitFailureReason = GpuInkCanvasHost.LastAttachFailureReason;
                LogHelper.WriteLogToFile(
                    "[GpuInk] 未启用 GPU 墨迹渲染器，继续使用 WPF InkPresenter",
                    LogHelper.LogType.Warning);
            }
        }

        private void ShutdownGpuInkHost()
        {
            RestoreWpfLiveInkRendering();
            var host = _gpuInkHost;
            _gpuInkHost = null;
            host?.Dispose();
        }

        private void OnStrokeVisualRedrawn(StrokeVisual strokeVisual)
        {
            if (strokeVisual?.IsLaserStroke == true)
            {
                _inkFadeManager?.UpdateLiveLaserStroke(strokeVisual.Stroke, strokeVisual.PredictionPoints);
            }
            SyncDirectCompositionLiveStrokes();
        }

        private void SyncDirectCompositionLiveStrokes()
        {
            if (HasActiveLiveGpuAreaErasers())
                return;

            var host = _gpuInkHost;
            if (host == null || !host.UsingDirectComposition)
            {
                host?.ClearDirectCompositionLiveOverlay();
                RestoreWpfLiveInkRendering();
                return;
            }

            if (StrokeVisualList == null || StrokeVisualList.Count == 0)
            {
                host.ClearDirectCompositionLiveOverlay();
                RestoreWpfLiveInkRendering();
                return;
            }

            var liveStrokes = new List<Stroke>(StrokeVisualList.Count);
            foreach (StrokeVisual strokeVisual in StrokeVisualList.Values)
            {
                if (strokeVisual == null || strokeVisual.IsLaserStroke)
                    continue;
                Stroke stroke = strokeVisual.Stroke;
                if (stroke?.StylusPoints?.Count > 0)
                    liveStrokes.Add(stroke);
            }

            bool gpuOwnsLiveInk = liveStrokes.Count > 0
                && host.UpdateDirectCompositionLiveStrokes(liveStrokes);
            SetWpfLiveInkSuppressed(gpuOwnsLiveInk);
            foreach (StrokeVisual strokeVisual in StrokeVisualList.Values)
            {
                if (strokeVisual != null)
                    strokeVisual.SuppressVisualRendering = gpuOwnsLiveInk || strokeVisual.IsLaserStroke;
            }
        }

        private void SetWpfLiveInkSuppressed(bool suppressed)
        {
            if (_dcompLiveInkWpfSuppressed == suppressed)
                return;
            _dcompLiveInkWpfSuppressed = suppressed;
            double opacity = suppressed ? 0.0 : 1.0;
            if (RealtimeInkLayer != null)
                RealtimeInkLayer.Opacity = opacity;
            if (MultithreadedInkLayer != null)
                MultithreadedInkLayer.Opacity = opacity;
            if (_rawInkPresenter != null)
                _rawInkPresenter.Opacity = opacity;
        }

        private void RestoreWpfLiveInkRendering()
        {
            SetWpfLiveInkSuppressed(false);
            if (StrokeVisualList == null)
                return;
            foreach (StrokeVisual strokeVisual in StrokeVisualList.Values)
            {
                if (strokeVisual != null)
                    strokeVisual.SuppressVisualRendering = strokeVisual.IsLaserStroke;
            }
        }
    }
}
