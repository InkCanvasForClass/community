using Ink_Canvas.Ink.Composition;
using Ink_Canvas.Ink.WinRT;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace Ink_Canvas.Helpers
{
    internal readonly struct HudFrameSnapshot
    {
        public readonly double Fps;
        public readonly double WorstFrameMs;
        public readonly double AverageFrameMs;
        public readonly int FrameCount;
        public readonly double SinceLastFrameMs;
        public readonly bool IsAvailable;
        public readonly bool IsActive;

        public HudFrameSnapshot(
            double fps,
            double worstFrameMs,
            double averageFrameMs,
            int frameCount,
            double sinceLastFrameMs,
            bool isAvailable,
            bool isActive)
        {
            Fps = fps;
            WorstFrameMs = worstFrameMs;
            AverageFrameMs = averageFrameMs;
            FrameCount = frameCount;
            SinceLastFrameMs = sinceLastFrameMs;
            IsAvailable = isAvailable;
            IsActive = isActive;
        }
    }

    internal sealed class HudRuntimeSnapshot
    {
        public HudRuntimeSnapshot(
            bool winRtInkActive,
            string inputPath,
            string inputDetails,
            string canvasInkBackend,
            string wpfSurface,
            string recognitionEngine,
            string environment,
            string inkRuntime,
            IntPtr winRtInkOverlayHandle,
            string gpuInkState = null,
            string memoryRuntime = null,
            string wetInkBackend = null,
            string dryInkBackend = null,
            string gpuMemoryRuntime = null)
        {
            WinRtInkActive = winRtInkActive;
            InputPath = inputPath;
            InputDetails = inputDetails;
            CanvasInkBackend = canvasInkBackend;
            WpfSurface = wpfSurface;
            RecognitionEngine = recognitionEngine;
            Environment = environment;
            InkRuntime = inkRuntime;
            WinRtInkOverlayHandle = winRtInkOverlayHandle;
            GpuInkState = gpuInkState;
            MemoryRuntime = memoryRuntime;
            WetInkBackend = string.IsNullOrWhiteSpace(wetInkBackend)
                ? canvasInkBackend
                : wetInkBackend;
            DryInkBackend = string.IsNullOrWhiteSpace(dryInkBackend)
                ? gpuInkState
                : dryInkBackend;
            GpuMemoryRuntime = gpuMemoryRuntime;
        }

        public bool WinRtInkActive { get; }
        public string InputPath { get; }
        public string InputDetails { get; }
        public string CanvasInkBackend { get; }
        public string WetInkBackend { get; }
        public string DryInkBackend { get; }
        public string WpfSurface { get; }
        public string RecognitionEngine { get; }
        public string Environment { get; }
        public string InkRuntime { get; }
        public IntPtr WinRtInkOverlayHandle { get; }
        public string GpuInkState { get; }
        public string MemoryRuntime { get; }
        public string GpuMemoryRuntime { get; }
    }

    internal readonly struct HudWindowSnapshot
    {
        public HudWindowSnapshot(
            IntPtr handle,
            string name,
            string typeText,
            string className,
            bool isWpf,
            bool isVisible,
            bool isCloaked,
            bool isMinimized,
            bool isTopmost,
            bool isClickThrough,
            HudFrameSnapshot frames)
        {
            Handle = handle;
            Name = name;
            TypeText = typeText;
            ClassName = className;
            IsWpf = isWpf;
            IsVisible = isVisible;
            IsCloaked = isCloaked;
            IsMinimized = isMinimized;
            IsTopmost = isTopmost;
            IsClickThrough = isClickThrough;
            Frames = frames;
        }

        public IntPtr Handle { get; }
        public string Name { get; }
        public string TypeText { get; }
        public string ClassName { get; }
        public bool IsWpf { get; }
        public bool IsNative => !IsWpf;
        public bool IsVisible { get; }
        public bool IsCloaked { get; }
        public bool IsMinimized { get; }
        public bool IsTopmost { get; }
        public bool IsClickThrough { get; }
        public HudFrameSnapshot Frames { get; }
    }

    /// <summary>
    /// HUD 的窗口与帧采样器。
    ///
    /// WPF 的 CompositionTarget.Rendering 是 Dispatcher 级事件，没有公开的“单个
    /// HWND 出了几帧”接口。因此 WPF 窗口只在最近有输入/布局活动时继承当前 WPF
    /// 帧脉冲；原生下垫窗则由 D3D11 Present / DComp Present 精确记录，不用 WinRT
    /// Commit（提交次数不等于上屏帧数）混入窗口帧率。
    /// </summary>
    internal sealed class HudDiagnosticsRuntime : IDisposable
    {
        private const double StatsWindowMs = 1000.0;
        private const double ActivityHoldMs = 350.0;
        private const long NativeFrameMinIntervalTicks = 1;
        private const long WsExTopmost = 0x00000008L;
        private const long WsExTransparent = 0x00000020L;
        private const long WsExLayered = 0x00080000L;
        private const int DwmwaCloaked = 14;
        private const int MaxClassChars = 256;
        private const int MaxTitleChars = 512;

        private static readonly string[] IgnoredSystemWindowClasses =
        {
            "IME",
            "MSCTFIME UI",
            "GDI+ Hook Window Class"
        };

        private static HudDiagnosticsRuntime _active;

        private readonly object _gate = new object();
        private readonly Dictionary<IntPtr, WindowTimelineState> _wpfTimelines =
            new Dictionary<IntPtr, WindowTimelineState>();
        private readonly Dictionary<IntPtr, FrameTimeline> _nativeTimelines =
            new Dictionary<IntPtr, FrameTimeline>();
        private readonly Dictionary<IntPtr, HudWindowDescriptor> _descriptors =
            new Dictionary<IntPtr, HudWindowDescriptor>();
        private readonly List<IntPtr> _windowOrder = new List<IntPtr>();
        private readonly Dictionary<IntPtr, long> _lastNativeFrameTicks =
            new Dictionary<IntPtr, long>();

        private readonly Dictionary<UIElement, IntPtr> _activityTargets =
            new Dictionary<UIElement, IntPtr>();
        private readonly List<ActivityBinding> _activityBindings =
            new List<ActivityBinding>();

        private IntPtr _mainWindowHandle;
        private long _lastRenderingTimeTicks = long.MinValue;
        private bool _started;
        private bool _disposed;

        internal static bool HasActiveRuntime => Volatile.Read(ref _active) != null;

        internal void Start()
        {
            if (_started || _disposed) return;
            _started = true;
            Volatile.Write(ref _active, this);
            CompositionTarget.Rendering += OnCompositionRendering;
            ScanWindows();
        }

        /// <summary>
        /// UI 线程调用：枚举当前进程所有顶层 HWND，并为其中的 WPF 窗口/Popup 绑定活动源。
        /// </summary>
        internal void ScanWindows()
        {
            if (_disposed) return;

            var application = Application.Current;
            var windowMap = new Dictionary<IntPtr, Window>();
            MainWindow mainWindow = null;
            if (application?.Windows != null)
            {
                foreach (Window window in application.Windows.Cast<Window>().ToArray())
                {
                    if (window == null) continue;
                    if (window is MainWindow candidateMain)
                        mainWindow = candidateMain;
                    try
                    {
                        IntPtr handle = new WindowInteropHelper(window).Handle;
                        if (handle != IntPtr.Zero)
                            windowMap[handle] = window;
                    }
                    catch
                    {
                        // 窗口正在销毁时忽略。
                    }
                }
            }

            if (mainWindow == null)
                mainWindow = application?.MainWindow as MainWindow;

            var descriptors = new List<HudWindowDescriptor>();
            var desiredActivityTargets = new Dictionary<IntPtr, UIElement>();
            uint processId = (uint)Environment.ProcessId;

            EnumWindows((hwnd, _) =>
            {
                try
                {
                    GetWindowThreadProcessId(hwnd, out uint windowProcessId);
                    if (windowProcessId != processId)
                        return true;

                    string className = ReadClassName(hwnd);
                    if (IsIgnoredSystemWindowClass(className))
                        return true;

                    windowMap.TryGetValue(hwnd, out Window wpfWindow);
                    UIElement rootVisual = null;
                    if (wpfWindow == null)
                    {
                        try
                        {
                            rootVisual = HwndSource.FromHwnd(hwnd)?.RootVisual as UIElement;
                        }
                        catch
                        {
                            rootVisual = null;
                        }
                    }

                    string title = wpfWindow?.Title;
                    if (string.IsNullOrWhiteSpace(title))
                        title = ReadWindowTitle(hwnd);

                    long exStyle = ReadExStyle(hwnd);
                    bool visible = IsWindowVisible(hwnd);
                    bool cloaked = IsWindowCloaked(hwnd);
                    bool minimized = IsIconic(hwnd);
                    bool isPopup = rootVisual != null
                        && string.Equals(
                            rootVisual.GetType().Name,
                            "PopupRoot",
                            StringComparison.Ordinal);
                    bool isWpf = wpfWindow != null
                        || isPopup
                        || className.StartsWith(
                            "HwndWrapper[",
                            StringComparison.OrdinalIgnoreCase);

                    HudWindowDescriptor descriptor = DescribeWindow(
                        hwnd,
                        className,
                        title,
                        exStyle,
                        visible,
                        cloaked,
                        minimized,
                        isWpf,
                        isPopup,
                        wpfWindow);
                    descriptors.Add(descriptor);

                    UIElement activityElement = (UIElement)wpfWindow
                        ?? rootVisual;
                    if (isWpf && activityElement != null)
                        desiredActivityTargets[hwnd] = activityElement;
                }
                catch
                {
                    // 单个窗口消失或不可读不应中断整个列表。
                }
                return true;
            }, IntPtr.Zero);

            IntPtr mainHandle = IntPtr.Zero;
            if (mainWindow != null)
            {
                try { mainHandle = new WindowInteropHelper(mainWindow).Handle; }
                catch { mainHandle = IntPtr.Zero; }
            }

            var seen = new HashSet<IntPtr>();
            lock (_gate)
            {
                _windowOrder.Clear();
                _descriptors.Clear();
                foreach (var descriptor in descriptors)
                {
                    seen.Add(descriptor.Handle);
                    _descriptors[descriptor.Handle] = descriptor;
                    _windowOrder.Add(descriptor.Handle);
                }

                foreach (IntPtr stale in _wpfTimelines.Keys
                             .Where(handle => !seen.Contains(handle))
                             .ToArray())
                {
                    _wpfTimelines.Remove(stale);
                }
                foreach (IntPtr stale in _nativeTimelines.Keys
                             .Where(handle => !seen.Contains(handle))
                             .ToArray())
                {
                    _nativeTimelines.Remove(stale);
                }
                foreach (IntPtr stale in _lastNativeFrameTicks.Keys
                             .Where(handle => !seen.Contains(handle))
                             .ToArray())
                {
                    _lastNativeFrameTicks.Remove(stale);
                }

                _mainWindowHandle = mainHandle;
            }

            SynchronizeActivityTargets(desiredActivityTargets);
        }

        internal HudWindowSnapshot[] TakeWindowSnapshots()
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                var snapshots = new HudWindowSnapshot[_windowOrder.Count];
                for (int i = 0; i < _windowOrder.Count; i++)
                {
                    IntPtr handle = _windowOrder[i];
                    if (!_descriptors.TryGetValue(handle, out var descriptor))
                        continue;

                    HudFrameSnapshot frames;
                    if (descriptor.IsWpf)
                    {
                        if (!_wpfTimelines.TryGetValue(handle, out var state))
                        {
                            state = new WindowTimelineState();
                            _wpfTimelines[handle] = state;
                        }
                        frames = TakeTimelineSnapshot(
                            state.Timeline,
                            now,
                            available: true,
                            active: now <= state.ActiveUntilTicks);
                    }
                    else
                    {
                        if (!_nativeTimelines.TryGetValue(handle, out var timeline))
                        {
                            timeline = new FrameTimeline();
                            _nativeTimelines[handle] = timeline;
                        }
                        frames = TakeTimelineSnapshot(
                            timeline,
                            now,
                            available: true,
                            active: true);
                    }

                    snapshots[i] = new HudWindowSnapshot(
                        descriptor.Handle,
                        descriptor.Name,
                        descriptor.TypeText,
                        descriptor.ClassName,
                        descriptor.IsWpf,
                        descriptor.IsVisible,
                        descriptor.IsCloaked,
                        descriptor.IsMinimized,
                        descriptor.IsTopmost,
                        descriptor.IsClickThrough,
                        frames);
                }
                return snapshots;
            }
        }

        internal static string ClassifyWpfWindowType(Window window)
        {
            if (window == null)
                return "WPF";
            if (window is PerformanceTransparentWin performanceWindow)
            {
                return performanceWindow.IsUsingWindowChromeRendering
                    ? "WindowChrome"
                    : "WPF 分层";
            }
            if (window.AllowsTransparency)
                return "WPF 分层";
            if (WindowChrome.GetWindowChrome(window) != null)
                return "WindowChrome";
            return "WPF 原生";
        }

        private void SynchronizeActivityTargets(
            Dictionary<IntPtr, UIElement> desiredActivityTargets)
        {
            var staleElements = new List<UIElement>();
            foreach (var pair in _activityTargets)
            {
                if (!desiredActivityTargets.TryGetValue(pair.Value, out UIElement desired)
                    || !ReferenceEquals(desired, pair.Key))
                {
                    staleElements.Add(pair.Key);
                }
            }

            foreach (UIElement element in staleElements)
                DetachActivitySource(element);

            foreach (var pair in desiredActivityTargets)
            {
                if (_activityTargets.ContainsKey(pair.Value))
                    continue;
                AttachActivitySource(pair.Value, pair.Key);
            }
        }

        private void AttachActivitySource(UIElement element, IntPtr handle)
        {
            if (element == null || handle == IntPtr.Zero
                || _activityTargets.ContainsKey(element))
                return;

            _activityTargets[element] = handle;
            RoutedEventHandler activityHandler = OnActivityEvent;

            element.AddHandler(UIElement.PreviewMouseMoveEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewMouseDownEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewMouseWheelEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewTouchMoveEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewTouchDownEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewStylusMoveEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewStylusDownEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewKeyDownEvent, activityHandler, true);

            EventHandler layoutUpdatedHandler = null;
            if (element is FrameworkElement frameworkElement)
            {
                layoutUpdatedHandler = OnActivityLayoutUpdated;
                frameworkElement.LayoutUpdated += layoutUpdatedHandler;
            }

            EventHandler closedHandler = null;
            if (element is Window window)
            {
                closedHandler = (_, _) => DetachActivitySource(element);
                window.Closed += closedHandler;
            }

            _activityBindings.Add(new ActivityBinding(
                element,
                activityHandler,
                layoutUpdatedHandler,
                closedHandler));
        }

        private void DetachActivitySource(UIElement element)
        {
            for (int i = _activityBindings.Count - 1; i >= 0; i--)
            {
                var binding = _activityBindings[i];
                if (!ReferenceEquals(binding.Element, element)) continue;
                binding.Detach();
                _activityBindings.RemoveAt(i);
            }

            _activityTargets.Remove(element);
        }

        private void OnActivityEvent(object sender, RoutedEventArgs e)
        {
            if (sender is UIElement element
                && _activityTargets.TryGetValue(element, out IntPtr handle))
            {
                MarkActivity(handle);
            }
        }

        private void OnActivityLayoutUpdated(object sender, EventArgs e)
        {
            if (sender is UIElement element
                && _activityTargets.TryGetValue(element, out IntPtr handle))
            {
                MarkActivity(handle);
            }
        }

        private void MarkActivity(IntPtr handle, double holdMs = ActivityHoldMs)
        {
            if (handle == IntPtr.Zero)
                return;

            long until = Stopwatch.GetTimestamp()
                + (long)(holdMs * Stopwatch.Frequency / 1000.0);
            lock (_gate)
            {
                if (!_wpfTimelines.TryGetValue(handle, out var state))
                {
                    state = new WindowTimelineState();
                    _wpfTimelines[handle] = state;
                }
                if (until > state.ActiveUntilTicks)
                    state.ActiveUntilTicks = until;
            }
        }

        private void OnCompositionRendering(object sender, EventArgs e)
        {
            long renderingTimeTicks =
                (e as System.Windows.Media.RenderingEventArgs)?.RenderingTime.Ticks ?? 0L;
            if (renderingTimeTicks != 0L
                && renderingTimeTicks == _lastRenderingTimeTicks)
            {
                return;
            }
            _lastRenderingTimeTicks = renderingTimeTicks;

            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                foreach (var pair in _wpfTimelines)
                {
                    if (now <= pair.Value.ActiveUntilTicks)
                        pair.Value.Timeline.Record(now);
                }
            }
        }

        private void RecordNativeFrame(IntPtr handle)
        {
            if (handle == IntPtr.Zero)
                return;

            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                if (_lastNativeFrameTicks.TryGetValue(handle, out long last))
                {
                    long minimumInterval =
                        NativeFrameMinIntervalTicks * Stopwatch.Frequency / 1000;
                    if (now - last < minimumInterval)
                        return;
                }
                _lastNativeFrameTicks[handle] = now;

                if (!_nativeTimelines.TryGetValue(handle, out var timeline))
                {
                    timeline = new FrameTimeline();
                    _nativeTimelines[handle] = timeline;
                }
                timeline.Record(now);
            }
        }

        private static HudFrameSnapshot TakeTimelineSnapshot(
            FrameTimeline timeline,
            long now,
            bool available,
            bool active)
        {
            timeline.Prune(now);
            var samples = timeline.Samples();
            double sinceLastMs = samples.Count == 0
                ? double.PositiveInfinity
                : ToMilliseconds(now - samples[samples.Count - 1]);
            if (samples.Count < 2)
            {
                return new HudFrameSnapshot(
                    0, 0, 0, samples.Count, sinceLastMs, available, active);
            }

            double spanMs = ToMilliseconds(samples[samples.Count - 1] - samples[0]);
            double worstMs = 0;
            double intervalSumMs = 0;
            for (int i = 1; i < samples.Count; i++)
            {
                double intervalMs = ToMilliseconds(samples[i] - samples[i - 1]);
                intervalSumMs += intervalMs;
                if (intervalMs > worstMs) worstMs = intervalMs;
            }

            double fps = spanMs > 0 ? (samples.Count - 1) * 1000.0 / spanMs : 0;
            double averageMs = intervalSumMs / Math.Max(1, samples.Count - 1);
            return new HudFrameSnapshot(
                fps,
                worstMs,
                averageMs,
                samples.Count,
                sinceLastMs,
                available,
                active);
        }

        private static double ToMilliseconds(long stopwatchTicks)
        {
            return stopwatchTicks * 1000.0 / Stopwatch.Frequency;
        }

        internal static void NotifyCanvasActivity()
        {
            var runtime = Volatile.Read(ref _active);
            if (runtime == null) return;
            lock (runtime._gate)
            {
                runtime.MarkActivity(runtime._mainWindowHandle);
            }
        }

        internal static void NotifyNativeWindowFrame(IntPtr handle)
        {
            Volatile.Read(ref _active)?.RecordNativeFrame(handle);
        }

        internal static void NotifyPopupOpened(Popup popup)
        {
            var runtime = Volatile.Read(ref _active);
            if (runtime == null || popup?.Child == null) return;

            IntPtr handle = IntPtr.Zero;
            try
            {
                if (PresentationSource.FromVisual(popup.Child) is HwndSource source)
                    handle = source.Handle;
            }
            catch
            {
                // Popup 尚未完成 HwndSource 初始化，下一次扫描会补齐。
            }

            if (handle == IntPtr.Zero) return;
            runtime.AttachActivitySource(popup.Child, handle);
            runtime.MarkActivity(handle, holdMs: 700);
        }

        internal static void NotifyPopupClosed(Popup popup)
        {
        }

        private static HudWindowDescriptor DescribeWindow(
            IntPtr handle,
            string className,
            string title,
            long exStyle,
            bool visible,
            bool cloaked,
            bool minimized,
            bool isWpf,
            bool isPopup,
            Window wpfWindow)
        {
            bool isTopmost = (exStyle & WsExTopmost) != 0;
            bool isClickThrough = (exStyle & WsExTransparent) != 0;
            bool isLayered = (exStyle & WsExLayered) != 0;

            string name;
            string typeText;
            if (isWpf)
            {
                if (wpfWindow != null)
                {
                    name = FriendlyWpfWindowName(wpfWindow, title);
                    typeText = ClassifyWpfWindowType(wpfWindow);
                }
                else
                {
                    name = isPopup
                        ? "WPF Popup"
                        : !string.IsNullOrWhiteSpace(title)
                            ? title
                            : "WPF 窗口";
                    typeText = isPopup
                        ? (isLayered ? "WPF 分层 Popup" : "WPF Popup")
                        : (isLayered ? "WPF 分层" : "WPF 原生");
                }
            }
            else if (string.Equals(
                         className,
                         NativeCompositionWindow.WindowClassName,
                         StringComparison.Ordinal))
            {
                name = "原生下垫层";
                typeText = NativeCompositionWindow.TryDescribePresentation(
                    handle,
                    out string presentation)
                    ? presentation
                    : "原生 D3D11";
            }
            else if (string.Equals(
                         className,
                         WetInkOverlayWindow.WindowClassName,
                         StringComparison.Ordinal))
            {
                name = "WinRT 湿墨层";
                typeText = "原生 DComp · WinRT";
            }
            else if (className.StartsWith(
                         "InkCanvasForClass.D3D11MultiMouseCursorOverlay",
                         StringComparison.OrdinalIgnoreCase))
            {
                name = "多鼠标 DComp 层";
                typeText = "原生 DComp · 光标";
            }
            else if (className.StartsWith(
                         "InkCanvasForClass.Win32LayeredCursorSprite",
                         StringComparison.OrdinalIgnoreCase))
            {
                name = "多鼠标光标精灵";
                typeText = "原生分层 · 光标";
            }
            else if (string.Equals(className, "Magnifier", StringComparison.OrdinalIgnoreCase))
            {
                name = string.IsNullOrWhiteSpace(title) ? "放大镜" : title;
                typeText = "原生放大镜";
            }
            else if (className.StartsWith("tooltips_class32", StringComparison.OrdinalIgnoreCase))
            {
                name = string.IsNullOrWhiteSpace(title) ? "Tooltip" : title;
                typeText = "原生 Tooltip";
            }
            else
            {
                name = !string.IsNullOrWhiteSpace(title)
                    ? title
                    : string.IsNullOrWhiteSpace(className)
                        ? "未知窗口"
                        : className;
                typeText = isLayered ? "原生分层" : "原生 HWND";
            }

            return new HudWindowDescriptor(
                handle,
                string.IsNullOrWhiteSpace(name) ? "未命名窗口" : name,
                typeText,
                className ?? string.Empty,
                isWpf,
                visible,
                cloaked,
                minimized,
                isTopmost,
                isClickThrough,
                exStyle);
        }

        private static string FriendlyWpfWindowName(Window window, string title)
        {
            return window switch
            {
                MainWindow => "主窗口",
                FloatingToolbarWindow => "浮动工具栏",
                SidePanelChromeWindow => "侧边栏",
                ScreenChromeWindow => "屏幕 Chrome 层",
                LiquidGlassBarWindow => "玻璃栏",
                RenderFpsOverlay => "HUD",
                ClickThroughCursorWindow => "穿透光标层",
                ClickThroughShadowWindow => "穿透阴影层",
                HandySettingsWindow => "设置窗口",
                _ => !string.IsNullOrWhiteSpace(title)
                    ? title
                    : window.GetType().Name
            };
        }

        private static bool IsIgnoredSystemWindowClass(string className)
        {
            if (string.IsNullOrWhiteSpace(className))
                return false;
            foreach (string ignored in IgnoredSystemWindowClasses)
            {
                if (string.Equals(className, ignored, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        private static string ReadClassName(IntPtr handle)
        {
            var builder = new StringBuilder(MaxClassChars);
            int length = GetClassName(handle, builder, builder.Capacity);
            return length > 0 ? builder.ToString(0, length) : string.Empty;
        }

        private static string ReadWindowTitle(IntPtr handle)
        {
            var builder = new StringBuilder(MaxTitleChars);
            int length = GetWindowText(handle, builder, builder.Capacity);
            return length > 0 ? builder.ToString(0, length) : string.Empty;
        }

        private static long ReadExStyle(IntPtr handle)
        {
            try
            {
                return PInvoke.GetWindowLong(
                    new HWND(handle),
                    WINDOW_LONG_PTR_INDEX.GWL_EXSTYLE);
            }
            catch
            {
                return 0;
            }
        }

        private static bool IsWindowCloaked(IntPtr handle)
        {
            try
            {
                int hr = DwmGetWindowAttribute(
                    handle,
                    DwmwaCloaked,
                    out int cloaked,
                    sizeof(int));
                return hr >= 0 && cloaked != 0;
            }
            catch
            {
                return false;
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _started = false;
            if (ReferenceEquals(Volatile.Read(ref _active), this))
                Volatile.Write(ref _active, null);

            CompositionTarget.Rendering -= OnCompositionRendering;
            for (int i = _activityBindings.Count - 1; i >= 0; i--)
                _activityBindings[i].Detach();
            _activityBindings.Clear();
            _activityTargets.Clear();
            lock (_gate)
            {
                _descriptors.Clear();
                _windowOrder.Clear();
                _wpfTimelines.Clear();
                _nativeTimelines.Clear();
                _lastNativeFrameTicks.Clear();
            }
        }

        private sealed class HudWindowDescriptor
        {
            internal HudWindowDescriptor(
                IntPtr handle,
                string name,
                string typeText,
                string className,
                bool isWpf,
                bool visible,
                bool cloaked,
                bool minimized,
                bool topmost,
                bool clickThrough,
                long exStyle)
            {
                Handle = handle;
                Name = name;
                TypeText = typeText;
                ClassName = className;
                IsWpf = isWpf;
                IsVisible = visible;
                IsCloaked = cloaked;
                IsMinimized = minimized;
                IsTopmost = topmost;
                IsClickThrough = clickThrough;
                ExStyle = exStyle;
            }

            internal IntPtr Handle { get; }
            internal string Name { get; }
            internal string TypeText { get; }
            internal string ClassName { get; }
            internal bool IsWpf { get; }
            internal bool IsVisible { get; }
            internal bool IsCloaked { get; }
            internal bool IsMinimized { get; }
            internal bool IsTopmost { get; }
            internal bool IsClickThrough { get; }
            internal long ExStyle { get; }
        }

        private sealed class WindowTimelineState
        {
            internal FrameTimeline Timeline { get; } = new FrameTimeline();
            internal long ActiveUntilTicks;
        }

        private sealed class FrameTimeline
        {
            private readonly Queue<long> _ticks = new Queue<long>();

            internal void Record(long now)
            {
                _ticks.Enqueue(now);
                Prune(now);
            }

            internal void Prune(long now)
            {
                long minTick = now - (long)(StatsWindowMs * Stopwatch.Frequency / 1000.0);
                while (_ticks.Count > 0 && _ticks.Peek() < minTick)
                    _ticks.Dequeue();
            }

            internal List<long> Samples()
            {
                return new List<long>(_ticks);
            }
        }

        private sealed class ActivityBinding
        {
            private readonly RoutedEventHandler _activityHandler;
            private readonly EventHandler _layoutUpdatedHandler;
            private readonly EventHandler _closedHandler;

            internal ActivityBinding(
                UIElement element,
                RoutedEventHandler activityHandler,
                EventHandler layoutUpdatedHandler,
                EventHandler closedHandler)
            {
                Element = element;
                _activityHandler = activityHandler;
                _layoutUpdatedHandler = layoutUpdatedHandler;
                _closedHandler = closedHandler;
            }

            internal UIElement Element { get; }

            internal void Detach()
            {
                Element.RemoveHandler(UIElement.PreviewMouseMoveEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewMouseDownEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewMouseWheelEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewTouchMoveEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewTouchDownEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewStylusMoveEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewStylusDownEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewKeyDownEvent, _activityHandler);

                if (Element is FrameworkElement frameworkElement
                    && _layoutUpdatedHandler != null)
                {
                    frameworkElement.LayoutUpdated -= _layoutUpdatedHandler;
                }

                if (Element is Window window && _closedHandler != null)
                    window.Closed -= _closedHandler;
            }
        }

        private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool EnumWindows(
            EnumWindowsProc callback,
            IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(
            IntPtr hwnd,
            out uint processId);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(
            IntPtr hwnd,
            StringBuilder className,
            int maxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(
            IntPtr hwnd,
            StringBuilder text,
            int maxCount);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(
            IntPtr hwnd,
            int attribute,
            out int value,
            int valueSize);
    }
}
