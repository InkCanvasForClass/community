using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Ink_Canvas.Windows;
using Ink_Canvas.Windows.SettingsViews;

namespace Ink_Canvas.Helpers
{
    internal enum HudFrameTarget
    {
        Process,
        Canvas,
        Toolbar,
        Menu,
        Settings
    }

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
            string memoryRuntime = null)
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
        }

        public bool WinRtInkActive { get; }
        public string InputPath { get; }
        public string InputDetails { get; }
        public string CanvasInkBackend { get; }
        public string WpfSurface { get; }
        public string RecognitionEngine { get; }
        public string Environment { get; }
        public string InkRuntime { get; }
        public IntPtr WinRtInkOverlayHandle { get; }
        public string GpuInkState { get; }
        public string MemoryRuntime { get; }
    }

    internal readonly struct HudWinRtCanvasSnapshot
    {
        public HudWinRtCanvasSnapshot(
            HudFrameSnapshot commit,
            bool hasPresentedFps,
            double presentedFps)
        {
            Commit = commit;
            HasPresentedFps = hasPresentedFps;
            PresentedFps = presentedFps;
        }

        public HudFrameSnapshot Commit { get; }
        public bool HasPresentedFps { get; }
        public double PresentedFps { get; }
    }

    /// <summary>
    /// 右上角 HUD 的多目标帧率采样器。
    ///
    /// WPF 的 <see cref="CompositionTarget.Rendering"/> 是 Dispatcher 级事件，不提供
    /// "某个 HWND 自己出了几帧" 的公开接口。因此窗口行只在对应窗口最近有输入/动画时
    /// 接收当前 WPF 帧脉冲：这样静态窗口显示空闲，不会把进程级帧率复制成四个假读数。
    /// WinRT 湿墨走独立 DComp commit，由 InkCommitRequestHandler 直接计数。
    /// </summary>
    internal sealed class HudDiagnosticsRuntime : IDisposable
    {
        private const double StatsWindowMs = 1000.0;
        private const double IdleThresholdMs = 250.0;
        private const double ActivityHoldMs = 350.0;
        private const double MenuCloseHoldMs = 700.0;
        private static HudDiagnosticsRuntime _active;

        private readonly object _gate = new object();
        private readonly FrameTimeline _process = new FrameTimeline();
        private readonly FrameTimeline _canvas = new FrameTimeline();
        private readonly FrameTimeline _winRtCanvas = new FrameTimeline();
        private readonly FrameTimeline _toolbar = new FrameTimeline();
        private readonly FrameTimeline _menu = new FrameTimeline();
        private readonly FrameTimeline _settings = new FrameTimeline();
        private readonly HashSet<Popup> _openPopups =
            new HashSet<Popup>(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<UIElement, HudFrameTarget> _activityTargets =
            new Dictionary<UIElement, HudFrameTarget>();
        private readonly List<ActivityBinding> _activityBindings = new List<ActivityBinding>();
        private readonly DwmWindowPresentSampler _winRtPresentSampler =
            new DwmWindowPresentSampler();

        private long _lastRenderingTimeTicks = long.MinValue;
        private long _canvasActiveUntilTicks;
        private long _toolbarActiveUntilTicks;
        private long _menuActiveUntilTicks;
        private long _menuLastClosedTicks;
        private long _settingsActiveUntilTicks;
        private long _lastTrackScanTicks;
        private bool _mainCanvasAvailable;
        private bool _toolbarAvailable;
        private bool _settingsAvailable;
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

        /// <summary>UI 线程调用：把主画布、独立工具栏和设置窗口注册为活动源。</summary>
        internal void ScanWindows()
        {
            if (_disposed) return;

            long nowTicks = Stopwatch.GetTimestamp();
            long trackScanIntervalTicks = Stopwatch.Frequency / 2;
            lock (_gate)
            {
                if (nowTicks - _lastTrackScanTicks < trackScanIntervalTicks)
                    return;
                _lastTrackScanTicks = nowTicks;
            }

            var application = Application.Current;
            MainWindow mainWindow = application?.MainWindow as MainWindow;
            Window toolbarWindow = null;
            Window settingsWindow = null;
            if (application?.Windows != null)
            {
                foreach (Window window in application.Windows)
                {
                    if (mainWindow == null && window is MainWindow candidateMain)
                        mainWindow = candidateMain;
                    if (window is FloatingToolbarWindow && window.IsVisible)
                        toolbarWindow = window;
                    else if (window is HandySettingsWindow && window.IsVisible)
                        settingsWindow = window;
                }
            }

            _mainCanvasAvailable = mainWindow?.IsVisible == true && mainWindow.inkCanvas != null;
            if (_mainCanvasAvailable)
                AttachActivitySource(mainWindow.inkCanvas, HudFrameTarget.Canvas);
            _toolbarAvailable = toolbarWindow != null;
            _settingsAvailable = settingsWindow != null;
            if (toolbarWindow != null)
                AttachActivitySource(toolbarWindow, HudFrameTarget.Toolbar);
            if (settingsWindow != null)
                AttachActivitySource(settingsWindow, HudFrameTarget.Settings);
        }

        private void AttachActivitySource(UIElement element, HudFrameTarget target)
        {
            if (element == null || _activityTargets.ContainsKey(element))
                return;

            _activityTargets[element] = target;
            RoutedEventHandler activityHandler = OnActivityEvent;

            element.AddHandler(UIElement.PreviewMouseMoveEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewMouseDownEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewMouseWheelEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewTouchMoveEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewTouchDownEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewStylusMoveEvent, activityHandler, true);
            element.AddHandler(UIElement.PreviewStylusDownEvent, activityHandler, true);
            EventHandler layoutUpdatedHandler = null;
            if (element is FrameworkElement frameworkElement)
            {
                layoutUpdatedHandler = OnActivityLayoutUpdated;
                frameworkElement.LayoutUpdated += layoutUpdatedHandler;
            }

            EventHandler closedHandler = null;
            if (element is Window window)
            {
                closedHandler = (s, e) => DetachActivitySource(element);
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
                && _activityTargets.TryGetValue(element, out var target))
            {
                MarkActivity(target);
            }
        }

        private void OnActivityLayoutUpdated(object sender, EventArgs e)
        {
            if (sender is UIElement element
                && _activityTargets.TryGetValue(element, out var target))
            {
                MarkActivity(target);
            }
        }

        private void MarkActivity(HudFrameTarget target, double holdMs = ActivityHoldMs)
        {
            long until = Stopwatch.GetTimestamp()
                + (long)(holdMs * Stopwatch.Frequency / 1000.0);
            lock (_gate)
            {
                switch (target)
                {
                    case HudFrameTarget.Canvas:
                        if (until > _canvasActiveUntilTicks) _canvasActiveUntilTicks = until;
                        break;
                    case HudFrameTarget.Toolbar:
                        if (until > _toolbarActiveUntilTicks) _toolbarActiveUntilTicks = until;
                        break;
                    case HudFrameTarget.Menu:
                        if (until > _menuActiveUntilTicks) _menuActiveUntilTicks = until;
                        break;
                    case HudFrameTarget.Settings:
                        if (until > _settingsActiveUntilTicks) _settingsActiveUntilTicks = until;
                        break;
                }
            }
        }

        private void OnCompositionRendering(object sender, EventArgs e)
        {
            long renderingTimeTicks =
                (e as RenderingEventArgs)?.RenderingTime.Ticks ?? 0L;
            if (renderingTimeTicks != 0L
                && renderingTimeTicks == _lastRenderingTimeTicks)
            {
                return;
            }
            _lastRenderingTimeTicks = renderingTimeTicks;

            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                _process.Record(now);
                if (now <= _canvasActiveUntilTicks) _canvas.Record(now);
                if (now <= _toolbarActiveUntilTicks) _toolbar.Record(now);
                if (_openPopups.Count > 0 || now <= _menuActiveUntilTicks) _menu.Record(now);
                if (now <= _settingsActiveUntilTicks) _settings.Record(now);
            }
        }

        internal HudFrameSnapshot TakeSnapshot(HudFrameTarget target, bool winRtCanvas = false)
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                switch (target)
                {
                    case HudFrameTarget.Process:
                        return TakeTimelineSnapshot(_process, now, true, true);
                    case HudFrameTarget.Canvas:
                        if (winRtCanvas)
                            return TakeTimelineSnapshot(_winRtCanvas, now, true, true);
                        return TakeTimelineSnapshot(
                            _canvas,
                            now,
                            _mainCanvasAvailable,
                            now <= _canvasActiveUntilTicks);
                    case HudFrameTarget.Toolbar:
                        return TakeTimelineSnapshot(
                            _toolbar,
                            now,
                            _toolbarAvailable,
                            now <= _toolbarActiveUntilTicks);
                    case HudFrameTarget.Menu:
                        return TakeTimelineSnapshot(
                            _menu,
                            now,
                            _openPopups.Count > 0
                                || now - _menuLastClosedTicks
                                    <= MenuCloseHoldMs * Stopwatch.Frequency / 1000.0,
                            _openPopups.Count > 0 || now <= _menuActiveUntilTicks);
                    case HudFrameTarget.Settings:
                        return TakeTimelineSnapshot(
                            _settings,
                            now,
                            _settingsAvailable,
                            now <= _settingsActiveUntilTicks);
                    default:
                        return default;
                }
            }
        }

        internal HudWinRtCanvasSnapshot TakeWinRtCanvasSnapshot(IntPtr overlayHwnd)
        {
            long now = Stopwatch.GetTimestamp();
            HudFrameSnapshot commit;
            lock (_gate)
            {
                commit = TakeTimelineSnapshot(_winRtCanvas, now, true, true);
            }

            var presented = _winRtPresentSampler.Sample(overlayHwnd, now);
            return new HudWinRtCanvasSnapshot(
                commit,
                presented.HasValue,
                presented.Fps);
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

        private void RecordWinRtFrame()
        {
            long now = Stopwatch.GetTimestamp();
            lock (_gate)
            {
                _winRtCanvas.Record(now);
            }
        }

        internal static void NotifyCanvasActivity()
        {
            Volatile.Read(ref _active)?.MarkActivity(HudFrameTarget.Canvas);
        }

        internal static void NotifyWinRtCommit()
        {
            Volatile.Read(ref _active)?.RecordWinRtFrame();
        }

        internal static void NotifyPopupOpened(Popup popup)
        {
            var runtime = Volatile.Read(ref _active);
            if (runtime == null || popup == null) return;

            long now = Stopwatch.GetTimestamp();
            lock (runtime._gate)
            {
                runtime._openPopups.Add(popup);
                runtime._menuActiveUntilTicks = now
                    + (long)(ActivityHoldMs * Stopwatch.Frequency / 1000.0);
            }
        }

        internal static void NotifyPopupClosed(Popup popup)
        {
            var runtime = Volatile.Read(ref _active);
            if (runtime == null || popup == null) return;

            long now = Stopwatch.GetTimestamp();
            lock (runtime._gate)
            {
                runtime._openPopups.Remove(popup);
                runtime._menuLastClosedTicks = now;
                runtime._menuActiveUntilTicks = now
                    + (long)(ActivityHoldMs * Stopwatch.Frequency / 1000.0);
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
                _openPopups.Clear();
            }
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

        /// <summary>
        /// DComp commit 不等于 DWM 实际显示的 unique frame。这里按 WinRT 覆盖层 HWND
        /// 查询 DWM 的 cFramesDisplayed 增量，给 HUD 一个真实的上屏 FPS。
        /// </summary>
        private sealed class DwmWindowPresentSampler
        {
            private IntPtr _hwnd;
            private ulong _lastFrameCount;
            private long _lastSampleTick;
            private bool _seenFrameAdvance;

            internal PresentSample Sample(IntPtr hwnd, long now)
            {
                if (hwnd == IntPtr.Zero)
                {
                    Reset();
                    return default;
                }

                if (hwnd != _hwnd)
                {
                    Reset();
                    _hwnd = hwnd;
                }

                try
                {
                    var timing = new DwmTimingInfo
                    {
                        cbSize = (uint)Marshal.SizeOf<DwmTimingInfo>()
                    };
                    int hr = DwmGetCompositionTimingInfo(hwnd, out timing);
                    if (hr < 0)
                    {
                        Reset();
                        _hwnd = hwnd;
                        return default;
                    }

                    ulong frameCount = timing.cFramesDisplayed;
                    if (_lastSampleTick == 0)
                    {
                        _lastFrameCount = frameCount;
                        _lastSampleTick = now;
                        return default;
                    }

                    if (frameCount > _lastFrameCount)
                        _seenFrameAdvance = true;

                    double elapsedMs = ToMilliseconds(now - _lastSampleTick);
                    ulong frameDelta = frameCount >= _lastFrameCount
                        ? frameCount - _lastFrameCount
                        : 0;
                    _lastFrameCount = frameCount;
                    _lastSampleTick = now;

                    if (!_seenFrameAdvance || elapsedMs <= 0)
                        return default;

                    return new PresentSample(true, frameDelta * 1000.0 / elapsedMs);
                }
                catch
                {
                    Reset();
                    _hwnd = hwnd;
                    return default;
                }
            }

            private void Reset()
            {
                _hwnd = IntPtr.Zero;
                _lastFrameCount = 0;
                _lastSampleTick = 0;
                _seenFrameAdvance = false;
            }

            internal readonly struct PresentSample
            {
                internal PresentSample(bool hasValue, double fps)
                {
                    HasValue = hasValue;
                    Fps = fps;
                }

                internal bool HasValue { get; }
                internal double Fps { get; }
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DwmTimingInfo
        {
            internal uint cbSize;
            internal UnsignedRatio rateRefresh;
            internal ulong qpcRefreshPeriod;
            internal UnsignedRatio rateCompose;
            internal ulong qpcVBlank;
            internal ulong cRefresh;
            internal uint cDXRefresh;
            internal ulong qpcCompose;
            internal ulong cFrame;
            internal uint cDXPresent;
            internal ulong cRefreshFrame;
            internal ulong cFrameSubmitted;
            internal uint cDXPresentSubmitted;
            internal ulong cFrameConfirmed;
            internal uint cDXPresentConfirmed;
            internal ulong cRefreshConfirmed;
            internal uint cDXRefreshConfirmed;
            internal ulong cFramesLate;
            internal uint cFramesOutstanding;
            internal ulong cFrameDisplayed;
            internal ulong qpcFrameDisplayed;
            internal ulong cRefreshFrameDisplayed;
            internal ulong cFrameComplete;
            internal ulong qpcFrameComplete;
            internal ulong cFramePending;
            internal ulong qpcFramePending;
            internal ulong cFramesDisplayed;
            internal ulong cFramesComplete;
            internal ulong cFramesPending;
            internal ulong cFramesAvailable;
            internal ulong cFramesDropped;
            internal ulong cFramesMissed;
            internal ulong cRefreshNextDisplayed;
            internal ulong cRefreshNextPresented;
            internal ulong cRefreshesDisplayed;
            internal ulong cRefreshesPresented;
            internal ulong cRefreshStarted;
            internal ulong cPixelsReceived;
            internal ulong cPixelsDrawn;
            internal ulong cBuffersEmpty;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct UnsignedRatio
        {
            internal uint uiNumerator;
            internal uint uiDenominator;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetCompositionTimingInfo(
            IntPtr hwnd,
            out DwmTimingInfo timingInfo);

        private sealed class ActivityBinding
        {
            private readonly RoutedEventHandler _activityHandler;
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
            private readonly EventHandler _layoutUpdatedHandler;

            internal void Detach()
            {
                Element.RemoveHandler(UIElement.PreviewMouseMoveEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewMouseDownEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewMouseWheelEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewTouchMoveEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewTouchDownEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewStylusMoveEvent, _activityHandler);
                Element.RemoveHandler(UIElement.PreviewStylusDownEvent, _activityHandler);

                if (Element is FrameworkElement frameworkElement
                    && _layoutUpdatedHandler != null)
                {
                    frameworkElement.LayoutUpdated -= _layoutUpdatedHandler;
                }

                if (Element is Window window)
                {
                    if (_closedHandler != null)
                        window.Closed -= _closedHandler;
                }
            }
        }
    }
}
