using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private GpuInkCanvasHost _gpuInkHost;
        private bool _gpuInkInitAttempted;
        private string _gpuInkInitFailureReason;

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
                    $"[GpuInk] 已启用 D3D11 GPU 墨迹渲染器 (hardware={_gpuInkHost.IsHardware}, d3dImage={_gpuInkHost.UsingD3DImage})",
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
            var host = _gpuInkHost;
            _gpuInkHost = null;
            host?.Dispose();
        }
    }
}
