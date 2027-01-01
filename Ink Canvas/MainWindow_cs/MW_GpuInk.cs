using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;
using System;
using System.Collections.Generic;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private GpuInkCanvasHost _gpuInkHost;
        private bool _gpuInkInitAttempted;
        private string _gpuInkInitFailureReason;
        private bool _dcompLiveInkWpfSuppressed;
        private int _dcompLiveSyncBatchDepth;
        private bool _dcompLiveSyncPending;
        private bool _dcompLivePresentRetryPending;
        private bool _dcompLiveRetryRenderingHooked;
        private DispatcherTimer _dcompLiveRetryTimer;
        private readonly List<Stroke> _dcompLiveStrokeScratch = new List<Stroke>();

        internal bool IsGpuInkActive => _gpuInkHost?.IsActive == true;

        internal bool IsDirectCompositionLiveOverlayCandidate =>
            !_isVideoPresenterSpecialMode
            && !_nativeCompositionActive
            && _gpuInkHost?.CanAcceptDirectCompositionLiveStrokes == true
            && !HasActiveLiveGpuAreaErasers();

        internal bool IsDirectCompositionLivePresentRetryPending =>
            _dcompLivePresentRetryPending;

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
            if (_nativeCompositionRequested)
                TryInitializeNativeCompositionWindow();
            IntPtr nativeTarget = _nativeCompositionWindow?.Handle ?? IntPtr.Zero;
            _gpuInkHost = GpuInkCanvasHost.TryAttach(inkCanvas, nativeTarget);
            if (_gpuInkHost != null)
            {
                if (nativeTarget != IntPtr.Zero)
                    ActivateNativeCompositionAfterGpuAttach();
                _gpuInkInitFailureReason = null;
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 已启用 D3D11 GPU 墨迹渲染器 (hardware={_gpuInkHost.IsHardware}, " +
                    $"dcompPreferred={_gpuInkHost.UsesDirectCompositionLayout}, " +
                    $"d3dImage={_gpuInkHost.UsingD3DImage}, " +
                    $"native={_nativeCompositionActive})",
                    LogHelper.LogType.Info);
            }
            else
            {
                DisposeNativeCompositionWindow();
                _gpuInkInitFailureReason = GpuInkCanvasHost.LastAttachFailureReason;
                LogHelper.WriteLogToFile(
                    "[GpuInk] 未启用 GPU 墨迹渲染器，继续使用 WPF InkPresenter",
                    LogHelper.LogType.Warning);
            }
        }

        private void ShutdownGpuInkHost()
        {
            CancelDirectCompositionLiveRetry();
            _dcompLiveSyncBatchDepth = 0;
            _dcompLiveSyncPending = false;
            RestoreWpfLiveInkRendering();
            var host = _gpuInkHost;
            _gpuInkHost = null;
            host?.Dispose();
            DisposeNativeCompositionWindow();
        }

        private void BeginDirectCompositionLiveSyncBatch()
        {
            _dcompLiveSyncBatchDepth++;
        }

        private void EndDirectCompositionLiveSyncBatch()
        {
            if (_dcompLiveSyncBatchDepth <= 0)
                return;
            _dcompLiveSyncBatchDepth--;
            if (_dcompLiveSyncBatchDepth != 0 || !_dcompLiveSyncPending)
                return;

            // DXGI Present1(DoNotWait) 刚刚因 WasStillDrawing 跳帧，本刷新周期内不再重复重绘，
            // 等下一 VSync 回调统一把积攒的增量点一次呈现即可。
            if (_dcompLivePresentRetryPending && StrokeVisualList != null && StrokeVisualList.Count > 0)
                return;

            _dcompLiveSyncPending = false;
            SyncDirectCompositionLiveStrokes();
        }

        private void OnStrokeVisualRedrawn(StrokeVisual strokeVisual)
        {
            if (strokeVisual?.IsLaserStroke == true)
            {
                _inkFadeManager?.UpdateLiveLaserStroke(strokeVisual.Stroke, strokeVisual.PredictionPoints);
            }
            if (_dcompLiveSyncBatchDepth > 0)
            {
                _dcompLiveSyncPending = true;
                return;
            }
            if (_dcompLivePresentRetryPending && IsDirectCompositionLiveOverlayCandidate)
            {
                _dcompLiveSyncPending = true;
                return;
            }
            SyncDirectCompositionLiveStrokes();
        }

        private void SyncDirectCompositionLiveStrokes()
        {
            // 原生下层窗模式下，WPF 自绘湿墨留在上层主窗口，由 WindowChrome 硬件合成。
            // DComp 只承载已提交的干墨、背景和摄像头，不能接管实时笔迹。
            if (_nativeCompositionActive)
            {
                CancelDirectCompositionLiveRetry();
                _gpuInkHost?.ClearDirectCompositionLiveOverlay();
                RestoreWpfLiveInkRendering();
                return;
            }

            // 视频展台湿墨迹固定走 WPF/WinRT；DComp 只负责展台已提交的干墨迹和摄像头画面。
            if (_isVideoPresenterSpecialMode)
            {
                CancelDirectCompositionLiveRetry();
                _gpuInkHost?.ClearDirectCompositionLiveOverlay();
                RestoreWpfLiveInkRendering();
                return;
            }

            if (HasActiveLiveGpuAreaErasers())
                return;

            var host = _gpuInkHost;
            if (host == null || !host.UsingDirectComposition)
            {
                CancelDirectCompositionLiveRetry();
                host?.ClearDirectCompositionLiveOverlay();
                RestoreWpfLiveInkRendering();
                return;
            }

            if (StrokeVisualList == null || StrokeVisualList.Count == 0)
            {
                CancelDirectCompositionLiveRetry();
                host.ClearDirectCompositionLiveOverlay();
                RestoreWpfLiveInkRendering();
                return;
            }

            _dcompLiveStrokeScratch.Clear();
            foreach (StrokeVisual strokeVisual in StrokeVisualList.Values)
            {
                if (strokeVisual == null || strokeVisual.IsLaserStroke)
                    continue;
                Stroke stroke = strokeVisual.Stroke;
                if (stroke?.StylusPoints?.Count > 0)
                    _dcompLiveStrokeScratch.Add(stroke);
            }

            bool gpuOwnsLiveInk = _dcompLiveStrokeScratch.Count > 0
                && host.UpdateDirectCompositionLiveStrokes(_dcompLiveStrokeScratch);
            _dcompLiveStrokeScratch.Clear();

            SetWpfLiveInkSuppressed(gpuOwnsLiveInk);
            foreach (StrokeVisual strokeVisual in StrokeVisualList.Values)
            {
                if (strokeVisual != null)
                    strokeVisual.SuppressVisualRendering = gpuOwnsLiveInk || strokeVisual.IsLaserStroke;
            }

            if (gpuOwnsLiveInk && host.LastDirectCompositionLivePresentWasSkipped)
                ScheduleDirectCompositionLiveRetry();
            else
                CancelDirectCompositionLiveRetry();
        }

        private void ScheduleDirectCompositionLiveRetry()
        {
            _dcompLivePresentRetryPending = true;
            if (!_dcompLiveRetryRenderingHooked)
            {
                CompositionTarget.Rendering += OnDirectCompositionLiveRetryRendering;
                _dcompLiveRetryRenderingHooked = true;
            }
            if (_dcompLiveRetryTimer == null)
            {
                double intervalMs = Math.Clamp(RenderPacingController.FrameBudgetMs * 0.5, 4.0, 8.0);
                _dcompLiveRetryTimer = new DispatcherTimer(
                    TimeSpan.FromMilliseconds(intervalMs),
                    DispatcherPriority.Render,
                    OnDirectCompositionLiveRetryTimerTick,
                    Dispatcher);
            }
            if (!_dcompLiveRetryTimer.IsEnabled)
                _dcompLiveRetryTimer.Start();
        }

        private void CancelDirectCompositionLiveRetry()
        {
            _dcompLivePresentRetryPending = false;
            if (_dcompLiveRetryRenderingHooked)
            {
                CompositionTarget.Rendering -= OnDirectCompositionLiveRetryRendering;
                _dcompLiveRetryRenderingHooked = false;
            }
            if (_dcompLiveRetryTimer != null && _dcompLiveRetryTimer.IsEnabled)
                _dcompLiveRetryTimer.Stop();
        }

        private void OnDirectCompositionLiveRetryRendering(object sender, EventArgs e)
        {
            FlushDirectCompositionLiveRetry();
        }

        private void OnDirectCompositionLiveRetryTimerTick(object sender, EventArgs e)
        {
            FlushDirectCompositionLiveRetry();
        }

        private void FlushDirectCompositionLiveRetry()
        {
            if (!_dcompLivePresentRetryPending)
            {
                CancelDirectCompositionLiveRetry();
                return;
            }
            _dcompLivePresentRetryPending = false;
            _dcompLiveSyncPending = false;
            SyncDirectCompositionLiveStrokes();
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
