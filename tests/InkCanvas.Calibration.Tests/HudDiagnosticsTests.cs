using Ink_Canvas;
using Ink_Canvas.Helpers;
using Ink_Canvas.Ink.Composition;
using Ink_Canvas.Ink.Gpu;
using Ink_Canvas.Windows.SettingsViews.Helpers;
using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Shell;
using System.Windows.Threading;

namespace InkCanvas.Calibration.Tests
{
    internal static class HudDiagnosticsTests
    {
        public static void RunAll()
        {
            SettingsAndSnapshotKeepSeparatedBackends();
            GpuMemoryDescriptionAlwaysReturnsText();
            DryInkPreferenceSwitchesPresentation();
            DryInkPreferenceReadsFromStartupCache();
            WindowTypeClassifierRecognizesWindowChrome();
            WindowSamplerListsWpfAndNativeWindows();
            NativeCompositionLayoutSurvivesIdleSurfaceRelease();
            RenderOverlayConstructsWithAllSections();
        }

        private static void SettingsAndSnapshotKeepSeparatedBackends()
        {
            var settings = new HudDisplaySettings();
            Check(settings.ShowWindowFrames, "ShowWindowFrames must default to on");
            Check(settings.ShowCanvasBackend, "Legacy wet-ink toggle must remain readable");

            var snapshot = new HudRuntimeSnapshot(
                winRtInkActive: false,
                inputPath: "RawInput 进程内线程",
                inputDetails: null,
                canvasInkBackend: "WPF 自绘湿墨",
                wpfSurface: "WindowChrome · DWM",
                recognitionEngine: "形状识别 开 · WinRT",
                environment: "60Hz",
                inkRuntime: "墨迹线程",
                winRtInkOverlayHandle: IntPtr.Zero,
                gpuInkState: "D3D11 硬件 11_0 SM5.0",
                memoryRuntime: "工作集 100MB",
                wetInkBackend: "WPF 自绘湿墨 · 平滑开",
                dryInkBackend: "D3D11 干墨 · 原生 DirectComposition",
                gpuMemoryRuntime: "进程 128/1024MB");

            Check(snapshot.WetInkBackend.Contains("平滑开"),
                "Wet ink backend must be independent from input and dry ink");
            Check(snapshot.DryInkBackend.Contains("DirectComposition"),
                "Dry ink backend must be exposed separately");
            Check(snapshot.GpuMemoryRuntime.Contains("128"),
                "GPU memory runtime must be carried by the snapshot");
            Check(snapshot.InputPath.Contains("RawInput"),
                "Input source must be carried separately");
        }

        private static void GpuMemoryDescriptionAlwaysReturnsText()
        {
            string description = GpuMemoryDiagnostics.Describe();
            Check(!string.IsNullOrWhiteSpace(description),
                "GPU memory diagnostics must always return a status string");
            Check(description.Contains("MB") || description.Contains("不可用"),
                "GPU memory diagnostics must contain usage or an availability reason: " + description);
        }

        private static void DryInkPreferenceSwitchesPresentation()
        {
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedNative = GpuInkD3D11Engine.PreferNativeHwndPresentation;
            try
            {
                GpuInkD3D11Engine.ApplyDryInkPresenterPreference(
                    DryInkPresentationBackend.HwndSwapChain,
                    respectEnvironmentOverride: false);
                Check(!GpuInkD3D11Engine.PreferDirectCompositionPresent,
                    "HWND SwapChain mode must disable DirectComposition");
                Check(GpuInkD3D11Engine.PreferNativeHwndPresentation,
                    "HWND SwapChain mode must keep native presentation enabled");

                GpuInkD3D11Engine.ApplyDryInkPresenterPreference(
                    DryInkPresentationBackend.WpfFallback,
                    respectEnvironmentOverride: false);
                Check(!GpuInkD3D11Engine.PreferDirectCompositionPresent
                      && !GpuInkD3D11Engine.PreferNativeHwndPresentation,
                    "WPF fallback mode must disable both native presenters");

                GpuInkD3D11Engine.ApplyDryInkPresenterPreference(
                    DryInkPresentationBackend.Auto,
                    respectEnvironmentOverride: false);
                Check(GpuInkD3D11Engine.PreferNativeHwndPresentation,
                    "Auto mode on Windows 7+ must keep the native HWND path available");
                if (Environment.OSVersion.Version >= new Version(6, 2))
                {
                    Check(GpuInkD3D11Engine.PreferDirectCompositionPresent,
                        "Auto mode on Windows 8+ must prefer DirectComposition");
                }
            }
            finally
            {
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferNativeHwndPresentation = savedNative;
            }
        }

        private static void DryInkPreferenceReadsFromStartupCache()
        {
            string previousCache = App.CachedSettingsJson;
            DryInkPresentationBackend? previousSetting =
                SettingsManager.Settings?.Advanced?.DryInkPresenter;
            try
            {
                App.UpdateCachedSettingsJson(
                    "{\"advanced\":{\"dryInkPresenter\":2}}");
                Check(SettingsManager.ReadDryInkPresenterForStartup()
                      == DryInkPresentationBackend.HwndSwapChain,
                    "Startup cache did not restore the manual HWND SwapChain choice");

                App.UpdateCachedSettingsJson(
                    "{\"advanced\":{\"dryInkPresenter\":\"DirectComposition\"}}");
                Check(SettingsManager.ReadDryInkPresenterForStartup()
                      == DryInkPresentationBackend.DirectComposition,
                    "Startup cache did not restore the named DirectComposition choice");
            }
            finally
            {
                if (!string.IsNullOrEmpty(previousCache))
                    App.UpdateCachedSettingsJson(previousCache);
                else
                    App.ClearCachedSettingsJson();
                if (SettingsManager.Settings?.Advanced != null)
                    SettingsManager.Settings.Advanced.DryInkPresenter = previousSetting;
            }
        }

        private static void WindowSamplerListsWpfAndNativeWindows()
        {
            Window wpfWindow = null;
            Popup popup = null;
            IntPtr nativeHandle = IntPtr.Zero;
            var diagnostics = new HudDiagnosticsRuntime();
            try
            {
                wpfWindow = new Window
                {
                    Title = "HUD Window Probe",
                    Width = 120,
                    Height = 80,
                    Left = -32000,
                    Top = -32000,
                    WindowStyle = WindowStyle.None,
                    ShowInTaskbar = false,
                    ShowActivated = false,
                    AllowsTransparency = true,
                    Background = Brushes.Transparent
                };
                wpfWindow.Show();
                PumpDispatcher();
                IntPtr wpfHandle = new WindowInteropHelper(wpfWindow).Handle;
                Check(wpfHandle != IntPtr.Zero, "WPF probe window did not create an HWND");

                popup = new Popup
                {
                    Child = new Border
                    {
                        Width = 64,
                        Height = 32,
                        Background = Brushes.Red
                    },
                    PlacementTarget = wpfWindow,
                    Placement = PlacementMode.Center,
                    StaysOpen = true,
                    AllowsTransparency = true,
                    IsOpen = true
                };
                PumpDispatcher();
                HwndSource popupSource =
                    PresentationSource.FromVisual(popup.Child) as HwndSource;
                Check(popupSource != null && popupSource.Handle != IntPtr.Zero,
                    "WPF probe popup did not create an HWND");
                IntPtr popupHandle = popupSource.Handle;

                nativeHandle = CreateWindowEx(
                    0x00080000 | 0x00000080 | 0x08000000,
                    "STATIC",
                    "HUD Native Probe",
                    unchecked((int)(0x80000000u | 0x10000000u)),
                    -32000,
                    -32000,
                    32,
                    32,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    GetModuleHandle(null),
                    IntPtr.Zero);
                Check(nativeHandle != IntPtr.Zero, "Native probe window did not create");

                diagnostics.Start();
                diagnostics.ScanWindows();
                HudWindowSnapshot[] windows = diagnostics.TakeWindowSnapshots();
                HudWindowSnapshot wpf = windows.FirstOrDefault(item => item.Handle == wpfHandle);
                HudWindowSnapshot native =
                    windows.FirstOrDefault(item => item.Handle == nativeHandle);

                Check(wpf.Handle == wpfHandle, "HUD window enumeration missed a WPF window");
                Check(wpf.IsWpf && wpf.Name == "HUD Window Probe",
                    "WPF probe window must keep its title and WPF classification");
                Check(wpf.TypeText.Contains("WPF"),
                    "WPF probe window type was not classified: " + wpf.TypeText);

                HudWindowSnapshot popupSnapshot =
                    windows.FirstOrDefault(item => item.Handle == popupHandle);
                Check(popupSnapshot.Handle == popupHandle && popupSnapshot.IsWpf,
                    "HUD window enumeration missed a WPF Popup");
                Check(popupSnapshot.TypeText.Contains("Popup"),
                    "WPF Popup type was not classified: " + popupSnapshot.TypeText);

                Check(native.Handle == nativeHandle,
                    "HUD window enumeration missed a native top-level window");
                Check(native.IsNative && native.TypeText.Contains("原生"),
                    "Native probe window type was not classified: " + native.TypeText);

                for (int i = 0; i < 5; i++)
                {
                    Thread.Sleep(4);
                    HudDiagnosticsRuntime.NotifyNativeWindowFrame(nativeHandle);
                }
                HudWindowSnapshot afterFrames = diagnostics
                    .TakeWindowSnapshots()
                    .First(item => item.Handle == nativeHandle);
                Check(afterFrames.Frames.FrameCount >= 2
                      && afterFrames.Frames.Fps > 0
                      && afterFrames.Frames.AverageFrameMs > 0,
                    "Native present notifications must produce per-window FPS/frame time");
            }
            finally
            {
                diagnostics.Dispose();
                try { popup?.IsOpen = false; } catch { }
                try { wpfWindow?.Close(); } catch { }
                if (nativeHandle != IntPtr.Zero)
                    DestroyWindow(nativeHandle);
                PumpDispatcher();
            }
        }

        private static void WindowTypeClassifierRecognizesWindowChrome()
        {
            var window = new Window { AllowsTransparency = false };
            WindowChrome.SetWindowChrome(window, new WindowChrome());
            string type = HudDiagnosticsRuntime.ClassifyWpfWindowType(window);
            Check(type == "WindowChrome",
                "System.Windows.Shell.WindowChrome must classify as WindowChrome: " + type);

            window.AllowsTransparency = true;
            type = HudDiagnosticsRuntime.ClassifyWpfWindowType(window);
            Check(type == "WPF 分层",
                "AllowsTransparency must classify as WPF layered: " + type);
        }

        private static void NativeCompositionLayoutSurvivesIdleSurfaceRelease()
        {
            bool savedBitmap = GpuInkD3D11Engine.PreferWriteableBitmapPresent;
            bool savedDComp = GpuInkD3D11Engine.PreferDirectCompositionPresent;
            bool savedNative = GpuInkD3D11Engine.PreferNativeHwndPresentation;
            try
            {
                GpuInkD3D11Engine.ApplyDryInkPresenterPreference(
                    DryInkPresentationBackend.Auto,
                    respectEnvironmentOverride: false);
                if (!NativeCompositionWindow.IsSupported)
                    return;

                using GpuInkD3D11Engine engine = GpuInkD3D11Engine.TryCreate();
                using NativeCompositionWindow native = NativeCompositionWindow.TryCreate();
                if (engine == null || native == null)
                    return;

                Check(engine.TryEnableNativePresentation(native.Handle),
                    "D3D11 engine must attach to the native composition window");
                Check(engine.UsingNativeCompositionLayout,
                    "Native composition layout must be reported after attach");
                Check(engine.UsingDirectComposition || engine.UsingNativeHwndPresentation,
                    "Native composition presenter must be active after attach");
                Check(engine.EnsureSurfaceSize(320, 180),
                    "Initial native composition surface must be available");
                long pinnedPresenterInstance =
                    engine.DirectCompositionPresenterInstance;
                IntPtr pinnedTarget = engine.DirectCompositionTargetHandle;
                IntPtr pinnedWetInkVisual =
                    engine.DirectCompositionWetInkHost?.NativePointer ?? IntPtr.Zero;

                engine.ReleaseIdleSurfaces(keepDCompPresenter: true);
                Check(engine.UsingDirectComposition
                      && engine.PixelWidth == 0
                      && engine.DirectCompositionTargetHandle == pinnedTarget
                      && engine.DirectCompositionPresenterInstance
                          == pinnedPresenterInstance
                      && (engine.DirectCompositionWetInkHost?.NativePointer
                          ?? IntPtr.Zero) == pinnedWetInkVisual,
                    "Pinned DComp presenter must survive empty-surface release for hosted WinRT");
                Check(engine.DirectCompositionCanvasContentCleared,
                    "Pinned DComp presenter must detach dry-ink content during empty-surface release");
                Check(engine.EnsureSurfaceSize(320, 180),
                    "Pinned DComp presenter must resize for the next stroke");

                engine.ReleaseIdleSurfaces();
                Check(engine.UsingNativeCompositionLayout,
                    "Releasing the empty stroke surface must not clear native layout classification");
                Check(native.IsValid,
                    "Native underlay HWND must stay alive after idle surface release");
                Check(engine.EnsureSurfaceSize(320, 180),
                    "The native composition surface must be rebuildable after clear");
                Check(engine.UsingDirectComposition && !engine.UsingD3DImage,
                    "Rebuilding after clear must return to native DComp instead of D3DImage");
            }
            finally
            {
                GpuInkD3D11Engine.PreferWriteableBitmapPresent = savedBitmap;
                GpuInkD3D11Engine.PreferDirectCompositionPresent = savedDComp;
                GpuInkD3D11Engine.PreferNativeHwndPresentation = savedNative;
            }
        }

        private static void RenderOverlayConstructsWithAllSections()
        {
            var snapshot = new HudRuntimeSnapshot(
                winRtInkActive: false,
                inputPath: "WPF 输入 · Stylus/Mouse/Touch",
                inputDetails: null,
                canvasInkBackend: "WPF 自绘湿墨",
                wpfSurface: "WindowChrome · DWM",
                recognitionEngine: "形状识别 开 · WinRT",
                environment: "60Hz",
                inkRuntime: "墨迹线程就绪",
                winRtInkOverlayHandle: IntPtr.Zero,
                gpuInkState: "已启用 · D3D11 硬件",
                memoryRuntime: "工作集 100MB",
                wetInkBackend: "WPF 自绘湿墨 · 平滑开",
                dryInkBackend: "D3D11 干墨 · 原生 DirectComposition",
                gpuMemoryRuntime: "进程 128/1024MB");

            RenderFpsOverlay overlay = null;
            try
            {
                overlay = new RenderFpsOverlay(() => snapshot);
                overlay.Show();
                PumpDispatcher();
                overlay.UpdateLayout();
                Check(overlay.ActualWidth >= overlay.MinWidth,
                    "HUD width collapsed below its minimum");
                Check(overlay.ActualHeight <= 32 + SystemParameters.WorkArea.Height,
                    "HUD exceeded the work-area height constraint");
                Check(overlay.Content is ScrollViewer,
                    "HUD content must remain scroll-constrained when every window is listed");
            }
            finally
            {
                try { overlay?.Close(); } catch { }
                PumpDispatcher();
            }
        }

        private static void PumpDispatcher()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(
                DispatcherPriority.ApplicationIdle,
                new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static void Check(bool condition, string message)
        {
            if (!condition)
                throw new InvalidOperationException(message);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(
            int exStyle,
            string className,
            string windowName,
            int style,
            int x,
            int y,
            int width,
            int height,
            IntPtr parent,
            IntPtr menu,
            IntPtr instance,
            IntPtr parameter);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool DestroyWindow(IntPtr hwnd);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr GetModuleHandle(string moduleName);
    }
}
