using System;
using Ink_Canvas.Helpers;
using Ink_Canvas.SettingsHost;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        /// <summary>
        /// 为右上角 HUD 汇总当前输入、渲染、GPU 干墨、识别后端与内存状态。只在 UI 线程读取。
        /// </summary>
        internal HudRuntimeSnapshot DescribeHudRuntimeSnapshot()
        {
            string inputPath;

            if (!IsRawInputStackEnabled)
            {
                inputPath = Settings?.Canvas?.UseWinRTInk == true
                    ? "系统 Pointer · WinRT 覆盖层"
                    : "WPF 原生";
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
            bool gpuActive = IsGpuInkActive;
            string canvasInkBackend;
            if (winRtActive)
            {
                canvasInkBackend = gpuActive
                    ? "WinRT 湿墨(DComp) · D3D11 GPU 干墨"
                    : "WinRT InkPresenter · DComp";
            }
            else if (Settings?.Canvas?.UseWinRTInk == true)
            {
                canvasInkBackend = "WinRT · " + DescribeWinRTInkPipelineState()
                    + (gpuActive ? " · GPU 干墨" : "");
            }
            else if (_rawInputInitialized && IsRawInputStackEnabled)
            {
                canvasInkBackend = gpuActive
                    ? "RawInput 湿墨 · D3D11 GPU 干墨"
                    : "RawInput 湿墨 · WPF";
            }
            else
            {
                canvasInkBackend = gpuActive
                    ? "WPF 湿墨 · D3D11 GPU 干墨"
                    : "WPF InkCanvas";
            }

            string gpuInkState = DescribeGpuInkState();

            string wpfSurface = IsUsingWindowChromeRendering
                ? "WindowChrome · DWM"
                : "分层窗口 · AllowsTransparency";
            if (IsScreenBackgroundFrozen)
                wpfSurface += " · 冻结背景";
            if (IsCurrentPageFrozen)
                wpfSurface += " · 冻结墨迹";
            if (IsTransparentHitThrough)
                wpfSurface += " · 穿透";

            var recognitionMode = ShapeRecognitionRouter.FromSettingsInt(
                Settings?.InkToShape?.ShapeRecognitionEngine ?? 0);
            bool useWinRtRecognition =
                ShapeRecognitionRouter.ResolveUseWinRt(recognitionMode);
            string recognitionEngine;
            switch (recognitionMode)
            {
                case ShapeRecognitionEngineMode.IACore:
                    recognitionEngine =
                        "IACore · " + IpcIACoreClient.Instance.DescribeStatus();
                    break;
                case ShapeRecognitionEngineMode.WinRT:
                    recognitionEngine = "WinRT";
                    break;
                default:
                    recognitionEngine = useWinRtRecognition
                        ? "Auto → WinRT"
                        : "Auto → IACore";
                    if (!useWinRtRecognition)
                    {
                        recognitionEngine +=
                            " · " + IpcIACoreClient.Instance.DescribeStatus();
                    }
                    break;
            }
            if (Settings?.InkToShape?.IsInkToShapeEnabled != true)
            {
                recognitionEngine += " · 形状识别关";
            }
            else
            {
                bool solidGeo = Settings.InkToShape.EnableSolidGeometryRecognition;
                int ctxCount = Settings.InkToShape.SolidGeometryContextStrokeCount;
                recognitionEngine += solidGeo
                    ? $" · 立体几何开({ctxCount}笔)"
                    : " · 立体几何关";
            }

            var pieces = RenderPacingController.DescribeEnvironment();
            double budgetMs = RenderPacingController.FrameBudgetMs;
            if (budgetMs > 0)
                pieces += $" · 预算 {budgetMs:F1}ms";
            if (RenderPacingController.IsUnlimitedFrameRate)
                pieces += " · 无限帧率";

            string inkRuntime;
            if (Settings?.Canvas?.UseWinRTInk == true)
            {
                inkRuntime = winRtActive
                    ? "WinRT 系统墨迹线程 · OS InkPresenter（WPF 多线程墨迹开关不适用）"
                    : "WinRT 未运行 · WPF 多线程墨迹开关仅在 WPF/RawInput 自绘时生效";
            }
            else if (InkLiveRender.Enabled)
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

            string ptrMode = (Settings?.Canvas?.PointerBrushTipMode ?? 0) switch
            {
                1 => "固定",
                _ => "模拟"
            };
            string penMode = (Settings?.Canvas?.PenPressureWidthMode ?? 0) switch
            {
                1 => "模拟",
                2 => "固定",
                _ => "压感"
            };
            inkRuntime += $" · 笔宽 指针:{ptrMode}/笔:{penMode}";

            double managedMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            int historyCount = timeMachine?.HistoryCount ?? 0;
            int baselineCount = timeMachine?.BaselineCount ?? 0;
            string historyText = baselineCount > 0
                ? $"{historyCount}(基线{baselineCount})"
                : $"{historyCount}";
            string memoryRuntime;
            if (PerformanceMonitorHelper.TryGetCurrentProcessMemoryMb(out double wsMb, out double privMb))
            {
                memoryRuntime = privMb > 0
                    ? $"工作集 {wsMb:F0}MB · 专用 {privMb:F0}MB · 托管 {managedMb:F0}MB · GC {g0}/{g1}/{g2} · 撤销 {historyText} · 设置缓存 {SettingsPageCache.Count}/{SettingsPageCache.MaxCachedPages}"
                    : $"工作集 {wsMb:F0}MB · 托管 {managedMb:F0}MB · GC {g0}/{g1}/{g2} · 撤销 {historyText} · 设置缓存 {SettingsPageCache.Count}/{SettingsPageCache.MaxCachedPages}";
            }
            else
            {
                memoryRuntime = $"托管 {managedMb:F0}MB · GC {g0}/{g1}/{g2} · 撤销 {historyText} · 设置缓存 {SettingsPageCache.Count}/{SettingsPageCache.MaxCachedPages}";
            }

            return new HudRuntimeSnapshot(
                winRtActive,
                inputPath,
                inputDetails,
                canvasInkBackend,
                wpfSurface,
                recognitionEngine,
                pieces,
                inkRuntime,
                WinRtInkOverlayHandle,
                gpuInkState,
                memoryRuntime);
        }
    }
}
