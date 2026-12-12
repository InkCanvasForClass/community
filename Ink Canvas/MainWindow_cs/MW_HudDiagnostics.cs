using Ink_Canvas.Helpers;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        /// <summary>
        /// 为右上角 HUD 汇总当前输入、渲染与识别后端状态。只在 UI 线程读取。
        /// </summary>
        internal HudRuntimeSnapshot DescribeHudRuntimeSnapshot()
        {
            string inputPath;

            if (!IsRawInputStackEnabled)
            {
                inputPath = "WPF 原生";
            }
            else if (!_rawInputInitialized)
            {
                inputPath = "RawInput 未启动";
                if (!string.IsNullOrWhiteSpace(_rawInputInitStatus))
                    inputPath += " · " + _rawInputInitStatus;
            }
            else if (_rawInputUsesHelper)
            {
                int pid = _rawInputHelperClient?.HelperPid ?? 0;
                string elevation = _rawInputHelperClient?.HelperElevated == true
                    ? "管理员"
                    : "普通";
                inputPath = $"RawInput helper PID={pid} · {elevation}";
            }
            else
            {
                inputPath = "RawInput 进程内";
            }

            string inputDetails = Settings?.Input?.ShowInputDebug == true
                ? DescribeRawInputDebugSnapshot(respectSettings: false)
                : null;

            bool winRtActive = IsWinRTInkPipelineAvailable;
            string canvasInkBackend;
            if (winRtActive)
            {
                canvasInkBackend = "WinRT InkPresenter · DComp";
            }
            else if (Settings?.Canvas?.UseWinRTInk == true)
            {
                canvasInkBackend = _winRTInkDisabled
                    ? "WinRT 故障 · 已回退 WPF"
                    : "WinRT 待命 · 当前为 WPF";
            }
            else if (_rawInputInitialized && IsRawInputStackEnabled)
            {
                canvasInkBackend = "RawInput 湿墨 · WPF";
            }
            else
            {
                canvasInkBackend = "WPF InkCanvas";
            }

            string wpfSurface = IsUsingWindowChromeRendering
                ? "WindowChrome · DWM"
                : "分层窗口 · AllowsTransparency";

            var recognitionMode = ShapeRecognitionRouter.FromSettingsInt(
                Settings?.InkToShape?.ShapeRecognitionEngine ?? 0);
            bool useWinRtRecognition =
                ShapeRecognitionRouter.ResolveUseWinRt(recognitionMode);
            string recognitionEngine;
            switch (recognitionMode)
            {
                case ShapeRecognitionEngineMode.IACore:
                    recognitionEngine = "IACore";
                    break;
                case ShapeRecognitionEngineMode.WinRT:
                    recognitionEngine = "WinRT";
                    break;
                default:
                    recognitionEngine = useWinRtRecognition
                        ? "Auto → WinRT"
                        : "Auto → IACore";
                    break;
            }
            if (Settings?.InkToShape?.IsInkToShapeEnabled != true)
                recognitionEngine += " · 形状识别关";

            var pieces = RenderPacingController.DescribeEnvironment();
            double budgetMs = RenderPacingController.FrameBudgetMs;
            if (budgetMs > 0)
                pieces += $" · 预算 {budgetMs:F1}ms";
            if (RenderPacingController.IsUnlimitedFrameRate)
                pieces += " · 无限帧率";

            string inkRuntime;
            if (InkLiveRender.Enabled)
            {
                inkRuntime = "墨迹线程 " + InkLiveRender.DescribeState();
                string latency = InkLatencyStats.Describe(InkLiveRender.IsReady);
                if (!string.IsNullOrWhiteSpace(latency))
                    inkRuntime += " · " + latency;
            }
            else
            {
                inkRuntime = "墨迹线程 关闭";
            }

            return new HudRuntimeSnapshot(
                winRtActive,
                inputPath,
                inputDetails,
                canvasInkBackend,
                wpfSurface,
                recognitionEngine,
                pieces,
                inkRuntime);
        }
    }
}
