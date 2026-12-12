using Ink_Canvas.IPC;
using InkCanvasPPTAgent.Contracts;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace Ink_Canvas.Helpers
{
    public sealed class PPTAgentLinkManager : IPPTLinkManager
    {
        private readonly object _stateLock = new object();
        private PPTAgentPipeClient _client;
        private PPTState _lastState = new PPTState();
        private bool _lastConnected;
        private bool _lastIsRunning;
        private int _lastSlideIndex;
        private string _lastPresentationName;
        private bool _disposed;

        private readonly string _pipeName;

        public PPTAgentLinkManager() : this(PipeConstants.PipeName) { }

        internal PPTAgentLinkManager(string pipeName) => _pipeName = pipeName;

        public event Action<object> SlideShowBegin;
        public event Action<object> SlideShowNextSlide;
        public event Action<object> SlideShowEnd;
        public event Action<object> PresentationOpen;
        public event Action<object> PresentationClose;
        public event Action<bool> PPTConnectionChanged;
        public event Action<bool> SlideShowStateChanged;

        public bool IsConnected => _client?.IsConnected == true;
        public bool IsInSlideShow => GetStateSnapshot().IsRunning;
        public bool IsSupportWPS { get; set; }
        public bool SkipAnimationsWhenNavigating { get; set; }
        public int SlidesCount => GetStateSnapshot().TotalSlides;
        public object PPTApplication => null;

        public PPTState CurrentState => GetStateSnapshot();

        public void StartMonitoring()
        {
            if (_disposed) return;
            if (_client != null) return;

            _client = new PPTAgentPipeClient(_pipeName);
            _client.ConnectionChanged += OnConnectionChanged;
            _client.StateReceived += state => HandleState(state, null);
            _client.EventReceived += (eventName, state) => HandleState(state, eventName);
            _client.Start();

            LogHelper.WriteLogToFile("[PPT-Agent] 联动监控已启动", LogHelper.LogType.Info);
        }

        public void StopMonitoring(bool isShutdown = false)
        {
            var client = _client;
            if (client == null) return;

            client.ConnectionChanged -= OnConnectionChanged;
            client.Dispose();
            _client = null;
            OnConnectionChanged(false);
            LogHelper.WriteLogToFile("[PPT-Agent] 联动监控已停止", LogHelper.LogType.Info);
        }

        public void ReloadConnection()
        {
            StopMonitoring();
            StartMonitoring();
        }

        public bool TryStartSlideShow() => Send(PPTCommands.StartSlideShow);
        public bool TryEndSlideShow() => Send(PPTCommands.EndSlideShow);
        public bool TryNavigateNext() => Send(PPTCommands.Next);
        public bool TryNavigatePrevious() => Send(PPTCommands.Previous);

        public bool TryNavigateToSlide(int slideNumber)
        {
            if (slideNumber <= 0) return false;
            return Send(PPTCommands.GotoSlide, new GotoSlideRequest { SlideNumber = slideNumber });
        }

        public int GetCurrentSlideNumber() => GetStateSnapshot().SlideIndex;

        public string GetPresentationName() => GetStateSnapshot().PresentationName ?? string.Empty;

        public string GetPresentationPath() => null;

        public bool TryShowSlideNavigation() => Send(PPTCommands.ShowSlideNavigation);

        // Agent 架构下 COM 对象在 PowerPoint 进程内，主程序这边读不到该状态，统一按"不支持"处理。
        public bool TryShowSlideNavigationState() => false;

        public bool TryUnhideHiddenSlides() => Send(PPTCommands.UnhideHiddenSlides);

        public bool TryDisableAutoPlayTimings() => Send(PPTCommands.DisableAutoPlayTimings);

        public object GetCurrentActivePresentation() => null;

        public List<PPTSlideThumbnail> ExportSlideThumbnails(
            int width,
            int height,
            IProgress<double> progress = null,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var response = _client?.SendRequest<ExportSlideThumbnailsResponse>(
                PPTCommands.ExportSlideThumbnails,
                new ExportSlideThumbnailsRequest { Width = width, Height = height });

            cancellationToken.ThrowIfCancellationRequested();
            if (response?.Slides == null)
                return new List<PPTSlideThumbnail>();

            var result = response.Slides
                .Where(s => s != null && s.PngBytes != null)
                .Select(s => new PPTSlideThumbnail { SlideNumber = s.SlideNumber, PngBytes = s.PngBytes })
                .ToList();

            progress?.Report(1.0);
            return result;
        }

        public SmartRegionsResponse GetSmartRegions()
        {
            return _client?.SendRequest<SmartRegionsResponse>(PPTCommands.GetSmartRegions)
                   ?? new SmartRegionsResponse();
        }

        private bool Send(string command, object data = null)
        {
            var result = _client?.SendCommand(command, data) == true;
            if (result)
            {
                LogHelper.WriteLogToFile($"[PPT-Agent] 命令已发送: {command}", LogHelper.LogType.Info);
            }
            else
            {
                LogHelper.WriteLogToFile($"PPT Agent 命令发送失败: {command}", LogHelper.LogType.Warning);
            }
            return result;
        }

        private void OnConnectionChanged(bool connected)
        {
            lock (_stateLock)
            {
                if (_lastConnected == connected) return;
                _lastConnected = connected;
                if (!connected)
                {
                    _lastState = new PPTState();
                    _lastIsRunning = false;
                    _lastSlideIndex = 0;
                    _lastPresentationName = null;
                }
            }

            LogHelper.WriteLogToFile(
                $"[PPT-Agent] 连接状态变化: connected={connected}, slide={GetStateSnapshot().SlideIndex}, running={GetStateSnapshot().IsRunning}",
                LogHelper.LogType.Info);
            PPTConnectionChanged?.Invoke(connected);
            if (!connected)
                SlideShowStateChanged?.Invoke(false);
        }

        private void HandleState(PPTState state, string eventName)
        {
            if (state == null) return;

            bool raiseConnection = false;
            bool raiseShowStateChanged = false;
            bool newShowState = false;
            bool raisePresentationOpen = false;
            bool raisePresentationClose = false;
            bool raiseSlideShowBegin = false;
            bool raiseSlideShowNext = false;
            bool raiseSlideShowEnd = false;

            lock (_stateLock)
            {
                var oldRunning = _lastIsRunning;
                var oldSlide = _lastSlideIndex;
                var oldId = _lastState.SlideId;
                var oldPresentation = _lastPresentationName;

                bool changedPresentation = MainWindow.DifferentShow(_lastState.PresentationFullName, oldPresentation,
                    state.PresentationFullName, state.PresentationName);
                _lastState = state;
                _lastIsRunning = state.IsRunning;
                _lastSlideIndex = state.SlideIndex;
                _lastPresentationName = state.PresentationName;

                if (!_lastConnected)
                {
                    _lastConnected = true;
                    raiseConnection = true;
                }

                if (!string.IsNullOrEmpty(eventName))
                {
                    raisePresentationOpen = eventName == PPTEvents.PresentationOpen;
                    raisePresentationClose = eventName == PPTEvents.PresentationClose;
                    raiseSlideShowBegin = eventName == PPTEvents.SlideShowBegin;
                    raiseSlideShowNext = eventName == PPTEvents.SlideShowNextSlide;
                    raiseSlideShowEnd = eventName == PPTEvents.SlideShowEnd;
                }
                else
                {
                    var hasPresentation = !string.IsNullOrEmpty(state.PresentationName);
                    var hadPresentation = !string.IsNullOrEmpty(oldPresentation);
                    raisePresentationOpen = hasPresentation && (!hadPresentation || !string.Equals(oldPresentation, state.PresentationName, StringComparison.OrdinalIgnoreCase));
                    raisePresentationClose = !hasPresentation && hadPresentation;
                    raiseSlideShowBegin = !oldRunning && state.IsRunning;
                    raiseSlideShowNext = oldRunning && state.IsRunning && oldSlide > 0 && state.SlideIndex > 0 &&
                        (oldSlide != state.SlideIndex || oldId != state.SlideId);
                    raiseSlideShowEnd = oldRunning && !state.IsRunning;
                }

                if (changedPresentation && oldRunning && state.IsRunning && !raiseSlideShowBegin &&
                    !raiseSlideShowEnd && !raisePresentationClose) raiseSlideShowNext = true;

                if (oldRunning != state.IsRunning || raiseSlideShowBegin || raiseSlideShowEnd)
                {
                    raiseShowStateChanged = true;
                    newShowState = state.IsRunning;
                }
            }

            if (raiseConnection || raisePresentationOpen || raisePresentationClose || raiseShowStateChanged || raiseSlideShowBegin || raiseSlideShowNext || raiseSlideShowEnd)
            {
                var reportedEvent = string.IsNullOrEmpty(eventName) ? "state" : eventName;
                LogHelper.WriteLogToFile(
                    $"[PPT-Agent] 状态事件: event={reportedEvent}, slide={state.SlideIndex}, running={state.IsRunning}, presentation={state.PresentationName}",
                    LogHelper.LogType.Info);
            }

            if (raiseConnection) PPTConnectionChanged?.Invoke(true);
            if (raisePresentationOpen) PresentationOpen?.Invoke(state);
            if (raisePresentationClose) PresentationClose?.Invoke(state);
            if (raiseShowStateChanged) SlideShowStateChanged?.Invoke(newShowState);
            if (raiseSlideShowBegin) SlideShowBegin?.Invoke(state);
            if (raiseSlideShowNext) SlideShowNextSlide?.Invoke(state);
            if (raiseSlideShowEnd) SlideShowEnd?.Invoke(state);
        }

        private PPTState GetStateSnapshot()
        {
            lock (_stateLock)
            {
                return new PPTState
                {
                    SlideIndex = _lastState.SlideIndex,
                    SlideId = _lastState.SlideId,
                    SlideIds = _lastState.SlideIds,
                    TotalSlides = _lastState.TotalSlides,
                    IsRunning = _lastState.IsRunning,
                    SlideShowWindowHandle = _lastState.SlideShowWindowHandle,
                    PresentationName = _lastState.PresentationName,
                    PresentationFullName = _lastState.PresentationFullName,
                    HasHiddenSlides = _lastState.HasHiddenSlides,
                    HasAutoPlayTimings = _lastState.HasAutoPlayTimings
                };
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            LogHelper.WriteLogToFile("[PPT-Agent] 开始释放联动管理器", LogHelper.LogType.Info);
            _disposed = true;
            StopMonitoring();
            LogHelper.WriteLogToFile("[PPT-Agent] 联动管理器已释放", LogHelper.LogType.Info);
        }
    }
}
