using System;
using Ink_Canvas.Helpers;
using Ink_Canvas.SettingsHost;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        /// <summary>
        /// 为右上角 HUD 汇总输入、湿墨、干墨、识别、窗口表面与内存/显存状态。
        /// 只在 UI 线程读取。
        /// </summary>
        internal HudRuntimeSnapshot DescribeHudRuntimeSnapshot()
        {
            var route = ResolveCurrentInkWetInkRoute();
            string inputPath = DescribeHudInputPath(route);
            string inputDetails = Settings?.Input?.ShowInputDebug == true
                ? DescribeRawInputDebugSnapshot(respectSettings: false)
                : null;

            bool winRtActive = IsWinRTInkPipelineAvailable;
            string wetInkBackend = DescribeHudWetInkBackend(route);
            string dryInkBackend = DescribeHudDryInkBackend();
            string gpuInkState = DescribeGpuInkState();

            string wpfSurface = IsUsingWindowChromeRendering
                ? "WindowChrome · DWM"
                : "分层窗口 · AllowsTransparency";
            if (_nativeCompositionActive)
                wpfSurface += " · 原生下垫模式";
            if (IsScreenBackgroundFrozen)
                wpfSurface += " · 冻结背景";
            if (IsCurrentPageFrozen)
                wpfSurface += " · 冻结墨迹";
            if (IsTransparentHitThrough)
                wpfSurface += " · 穿透";

            string recognitionEngine = DescribeHudRecognitionEngine();

            var environmentPieces = RenderPacingController.DescribeEnvironment();
            double budgetMs = RenderPacingController.FrameBudgetMs;
            if (budgetMs > 0)
                environmentPieces += $" · 预算 {budgetMs:F1}ms";
            if (RenderPacingController.IsUnlimitedFrameRate)
                environmentPieces += " · 无限帧率";

            string inkRuntime;
            if (IsWinRtInkRequested)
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

            string memoryRuntime = DescribeHudMemory();
            string gpuMemoryRuntime = _gpuInkHost != null
                ? _gpuInkHost.DescribeVideoMemory()
                : GpuMemoryDiagnostics.Describe();

            return new HudRuntimeSnapshot(
                winRtInkActive: winRtActive,
                inputPath: inputPath,
                inputDetails: inputDetails,
                canvasInkBackend: wetInkBackend,
                wpfSurface: wpfSurface,
                recognitionEngine: recognitionEngine,
                environment: environmentPieces,
                inkRuntime: inkRuntime,
                winRtInkOverlayHandle: WinRtInkOverlayHandle,
                gpuInkState: gpuInkState,
                memoryRuntime: memoryRuntime,
                wetInkBackend: wetInkBackend,
                dryInkBackend: dryInkBackend,
                gpuMemoryRuntime: gpuMemoryRuntime);
        }

        private string DescribeHudInputPath(InkWetInkRoute route)
        {
            string text;
            switch (route.EffectiveInputProvider)
            {
                case InkInputProvider.WmPointer:
                    text = "WM_POINTER · WinRT 输入门控";
                    if (route.RequestedInputProvider != InkInputProvider.WmPointer)
                    {
                        text += " · 备用输入 " +
                                FormatHudInputProvider(route.RequestedInputProvider);
                    }
                    break;
                case InkInputProvider.RawInput:
                    if (!_rawInputInitialized)
                    {
                        text = "RawInput 未启动";
                        if (!string.IsNullOrWhiteSpace(_rawInputInitStatus))
                            text += " · " + _rawInputInitStatus;
                    }
                    else if (_rawInputUsesHelper)
                    {
                        int pid = _rawInputHelperClient?.HelperPid ?? 0;
                        string elevation = _rawInputHelperClient?.HelperElevated == true
                            ? "管理员"
                            : "普通";
                        text = $"RawInput helper PID={pid} · {elevation}";
                    }
                    else
                    {
                        text = "RawInput 进程内线程";
                    }
                    break;
                default:
                    text = "WPF 输入 · Stylus/Mouse/Touch";
                    break;
            }

            if (route.RequestedInputProvider != route.EffectiveInputProvider
                && route.EffectiveInputProvider != InkInputProvider.WmPointer)
            {
                text = "请求 " + FormatHudInputProvider(route.RequestedInputProvider)
                    + " → " + text;
            }
            return text;
        }

        private string DescribeHudWetInkBackend(InkWetInkRoute route)
        {
            string backend;
            if (route.UsesWinRtInk)
            {
                backend = "WinRT InkPresenter · DComp · "
                    + DescribeWinRTInkPipelineState()
                    + " · 曲线平滑" + (IsRealtimeInkSmoothingEnabled ? "开" : "关")
                    + (Settings?.Canvas?.WinRtLaserWetBackend == WinRtLaserWetBackend.WpfInkCanvas
                        ? " · 激光回退WPF原生"
                        : " · 激光自绘");
                if (IsWinRTInkPipelineAvailable)
                {
                    bool hostedInNativeWindow =
                        _nativeCompositionActive
                        && _nativeCompositionWindow?.IsValid == true
                        && WinRtInkOverlayHandle == _nativeCompositionWindow.Handle;
                    backend += hostedInNativeWindow
                        ? " · 与干墨同窗(原生下垫)"
                        : " · 独立覆盖窗";
                }
            }
            else if (route.UsesWpfCustomWetInk)
            {
                string smoothing = IsRealtimeInkSmoothingEnabled ? "开" : "关";
                string prediction = IsRealtimeInkPredictionEnabled ? "开" : "关";
                string multithreaded =
                    InkWetInkRouteResolver.ResolveMultithreadedRealtimeRendering(Settings)
                        ? "开"
                        : "关";
                backend = $"WPF 自绘湿墨 · 平滑{smoothing}/预测{prediction}/多线程{multithreaded}"
                    + (InkLiveRender.Enabled ? " · InkLiveRender" : " · 主线程");
            }
            else
            {
                backend = "WPF InkCanvas 原生湿墨 · DynamicRenderer · 曲线平滑"
                    + (IsRealtimeInkSmoothingEnabled ? "开" : "关");
            }

            if (route.RequestedBackend != route.EffectiveBackend)
            {
                backend = "请求 " + FormatHudWetInkBackend(route.RequestedBackend)
                    + " → " + backend;
            }
            if (route.HasFallback)
                backend += " · 回退: " + route.FallbackReason;
            if (IsWinRtInkRequested && !route.UsesWinRtInk)
            {
                string winRtState = DescribeWinRTInkPipelineState();
                if (!string.IsNullOrWhiteSpace(winRtState)
                    && !string.Equals(winRtState, "未启用", StringComparison.Ordinal))
                {
                    backend += " · WinRT: " + winRtState;
                }
            }
            return backend;
        }

        private string DescribeHudDryInkBackend()
        {
            if (_gpuInkHost == null)
            {
                if (!_gpuInkInitAttempted)
                    return "WPF InkPresenter · GPU 干墨未初始化";
                return string.IsNullOrWhiteSpace(_gpuInkInitFailureReason)
                    ? "WPF InkPresenter · GPU 干墨已回退"
                    : "WPF InkPresenter · GPU 干墨回退: " + _gpuInkInitFailureReason;
            }

            if (!_gpuInkHost.IsActive)
            {
                string fallback = _gpuInkHost.FallbackReason;
                return string.IsNullOrWhiteSpace(fallback)
                    ? "WPF InkPresenter · GPU 干墨已回退"
                    : "WPF InkPresenter · GPU 干墨回退: " + fallback;
            }

            string backend;
            if (_gpuInkHost.UsingDirectComposition)
                backend = "D3D11 干墨 · 原生 DirectComposition";
            else if (_gpuInkHost.UsingNativeHwndPresentation)
                backend = "D3D11 干墨 · 原生 HWND SwapChain";
            else if (_gpuInkHost.UsingNativeCompositionLayout)
                backend = "D3D11 干墨 · 原生下垫(待命)";
            else if (_gpuInkHost.UsingD3DImage)
                backend = "D3D11 干墨 · WPF D3DImage";
            else
                backend = "D3D11 干墨 · WPF WriteableBitmap";

            backend += _gpuInkHost.IsHardware ? " · 硬件" : " · WARP";
            if (_nativeCompositionActive)
                backend += " · 原生下垫窗";
            return backend;
        }

        private string DescribeHudRecognitionEngine()
        {
            var inkToShape = Settings?.InkToShape;
            bool enabled = inkToShape?.IsInkToShapeEnabled == true;
            var mode = ShapeRecognitionRouter.FromSettingsInt(
                inkToShape?.ShapeRecognitionEngine ?? 0);
            bool useWinRt = ShapeRecognitionRouter.ResolveUseWinRt(mode);
            string selected = mode switch
            {
                ShapeRecognitionEngineMode.IACore => "IACore",
                ShapeRecognitionEngineMode.WinRT => "WinRT",
                _ => useWinRt ? "Auto→WinRT" : "Auto→IACore"
            };

            string shape = enabled
                ? $"形状识别 开 · {selected}"
                : $"形状识别 关 · 选择 {selected}";
            if (!useWinRt)
                shape += " · " + IpcIACoreClient.Instance.DescribeStatus();
            else if (!WinRtHandwritingRecognizer.IsApiAvailable)
                shape += " · WinRT 不可用";

            bool handwritingBeautify =
                inkToShape?.EnableWinRtHandwritingStrokeBeautify == true;
            string handwriting = handwritingBeautify
                ? "手写纠正 开"
                : "手写纠正 关";
            handwriting += WinRtHandwritingRecognizer.IsApiAvailable
                ? " · WinRT 可用"
                : " · WinRT 不可用";

            string solidGeometry;
            if (!enabled)
            {
                solidGeometry = "立体几何 关";
            }
            else if (inkToShape?.EnableSolidGeometryRecognition == true)
            {
                solidGeometry =
                    $"立体几何 开({inkToShape.SolidGeometryContextStrokeCount}笔)";
            }
            else
            {
                solidGeometry = "立体几何 关";
            }

            return $"{shape} · {handwriting} · {solidGeometry}";
        }

        private string DescribeHudMemory()
        {
            double managedMb = GC.GetTotalMemory(false) / (1024.0 * 1024.0);
            int g0 = GC.CollectionCount(0);
            int g1 = GC.CollectionCount(1);
            int g2 = GC.CollectionCount(2);
            int historyCount = timeMachine?.HistoryCount ?? 0;
            int baselineCount = timeMachine?.BaselineCount ?? 0;
            string historyText = baselineCount > 0
                ? $"{historyCount}(基线{baselineCount})"
                : $"{historyCount}";
            if (PerformanceMonitorHelper.TryGetCurrentProcessMemoryMb(
                    out double wsMb,
                    out double privMb))
            {
                return privMb > 0
                    ? $"工作集 {wsMb:F0}MB · 专用 {privMb:F0}MB · 托管 {managedMb:F0}MB · GC {g0}/{g1}/{g2} · 撤销 {historyText} · 设置缓存 {SettingsPageCache.Count}/{SettingsPageCache.MaxCachedPages}"
                    : $"工作集 {wsMb:F0}MB · 托管 {managedMb:F0}MB · GC {g0}/{g1}/{g2} · 撤销 {historyText} · 设置缓存 {SettingsPageCache.Count}/{SettingsPageCache.MaxCachedPages}";
            }

            return $"托管 {managedMb:F0}MB · GC {g0}/{g1}/{g2} · 撤销 {historyText} · 设置缓存 {SettingsPageCache.Count}/{SettingsPageCache.MaxCachedPages}";
        }

        private static string FormatHudInputProvider(InkInputProvider provider)
        {
            return provider switch
            {
                InkInputProvider.RawInput => "RawInput",
                InkInputProvider.WmPointer => "WM_POINTER",
                _ => "WPF"
            };
        }

        private static string FormatHudWetInkBackend(WetInkBackend backend)
        {
            return backend switch
            {
                WetInkBackend.WpfCustom => "WPF 自绘",
                WetInkBackend.WinRtInk => "WinRT Ink",
                _ => "WPF InkCanvas"
            };
        }
    }
}
