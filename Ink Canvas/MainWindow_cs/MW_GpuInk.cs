using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Gpu;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private GpuInkCanvasHost _gpuInkHost;

        internal bool IsGpuInkActive => _gpuInkHost?.IsActive == true;

        private void InitializeGpuInkHost()
        {
            if (_gpuInkHost != null || inkCanvas == null) return;
            _gpuInkHost = GpuInkCanvasHost.TryAttach(inkCanvas);
            if (_gpuInkHost != null)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 已启用 D3D11 GPU 墨迹渲染器 (hardware={_gpuInkHost.IsHardware}, d3dImage={_gpuInkHost.UsingD3DImage})",
                    LogHelper.LogType.Info);
            }
            else
            {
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
