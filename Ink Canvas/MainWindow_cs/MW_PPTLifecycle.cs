using Ink_Canvas.Helpers;
using InkCanvasPPTAgent.Contracts;
using Microsoft.Office.Interop.PowerPoint;
using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Ink_Canvas
{
    public partial class MainWindow
    {
        private enum PptPresentationEndReason
        {
            SlideShowEnd,
            PresentationClosed,
            ConnectionLost,
            UserRequested
        }

        private sealed class ExternalPresentationBeginRequest
        {
            public string SessionKey { get; set; }
            public int CurrentPage { get; set; }
            public int PageCount { get; set; }
            public Action ApplyAdditionalUi { get; set; }
        }

        private readonly PptPresentationLifecycle _pptPresentationLifecycle = new();
        private Task _pptPresentationBeginTask = Task.CompletedTask;
        private Task _pptPresentationEndTask = Task.CompletedTask;
        private bool _pptPresentationUiActive;
        private bool _pptPresentationEndRequested;
        private PptPresentationSessionToken _activePptSessionToken;

        internal PptPresentationPhase PptLifecyclePhase =>
            _pptPresentationLifecycle.Phase;

        internal PptPresentationKind PptPresentationKind =>
            _pptPresentationLifecycle.Kind;

        private void RequestPowerPointPresentationBegin(object payload)
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(
                    new Action(() => RequestPowerPointPresentationBegin(payload)),
                    DispatcherPriority.Normal);
                return;
            }

            string presentationKey = ResolvePresentationKey(payload);
            if (!_pptPresentationLifecycle.TryBegin(
                    PptPresentationKind.PowerPoint,
                    presentationKey,
                    payload,
                    out var token))
            {
                return;
            }

            _pptPresentationEndRequested = false;
            _activePptSessionToken = token;
            LogHelper.WriteLogToFile(
                $"[PPT] 会话开始: manager={_pptManager?.GetType().Name ?? "none"},kind={token.Kind}, generation={token.Generation}, presentation={presentationKey}," +
                $"phase={PptLifecyclePhase},uiMode={IsInPPTPresentationMode},folded={isFloatingBarFolded},pptAutoFold={Settings.Automation.IsAutoFoldInPPTSlideShow},ignoreAppAutoFold={Settings.Automation.IgnoreBackgroundAutoFoldDuringPpt}",
                LogHelper.LogType.Trace);
            _pptPresentationBeginTask = BeginPowerPointPresentationAsync(token, payload);
        }

        private async Task BeginPowerPointPresentationAsync(
            PptPresentationSessionToken token,
            object payload)
        {
            try
            {
                await BeginPowerPointPresentationCoreAsync(payload);
                if (!IsInPPTPresentationMode)
                {
                    _pptPresentationLifecycle.AbortStart(token);
                    EnsurePowerPointPresentationIdleUi();
                    return;
                }

                if (_pptPresentationLifecycle.TryActivate(token))
                {
                    _pptPresentationUiActive = IsInPPTPresentationMode;
                    LogHelper.WriteLogToFile(
                        $"[PPT] 会话已激活: manager={_pptManager?.GetType().Name ?? "none"},generation={token.Generation},phase={PptLifecyclePhase},folded={isFloatingBarFolded}",
                        LogHelper.LogType.Trace);
                }
                else if (_pptPresentationLifecycle.Phase == PptPresentationPhase.Starting)
                {
                    _pptPresentationLifecycle.AbortStart(token);
                    EnsurePowerPointPresentationIdleUi();
                }
            }
            catch (Exception ex)
            {
                _pptPresentationLifecycle.AbortStart(token);
                _pptPresentationUiActive = IsInPPTPresentationMode;
                _pptPresentationEndRequested = false;
                _activePptSessionToken = default;
                EnsurePowerPointPresentationIdleUi();
                LogHelper.WriteLogToFile(
                    $"[PPT] 放映开始会话初始化失败: {ex}",
                    LogHelper.LogType.Error);
            }
        }

        private Task RequestPowerPointPresentationEndAsync(
            object payload,
            PptPresentationEndReason reason)
        {
            if (!Dispatcher.CheckAccess())
            {
                return Dispatcher.InvokeAsync(
                        () => RequestPowerPointPresentationEndAsync(payload, reason))
                    .Task.Unwrap();
            }

            if (_pptPresentationLifecycle.Kind != PptPresentationKind.PowerPoint &&
                _pptPresentationLifecycle.Phase != PptPresentationPhase.Idle)
                return _pptPresentationEndTask;

            if (payload != null && DifferentShow(payload))
                return _pptPresentationEndTask;

            if (!_pptPresentationLifecycle.TryEnd(out var token))
            {
                if (_pptPresentationLifecycle.Phase == PptPresentationPhase.Idle &&
                    (_pptPresentationUiActive || IsInPPTPresentationMode))
                {
                    string key = ResolvePresentationKey(payload);
                    if (_pptPresentationLifecycle.TryBegin(
                            PptPresentationKind.PowerPoint,
                            key,
                            payload,
                            out _))
                    {
                        _pptPresentationLifecycle.TryEnd(out token);
                    }
                }
            }

            if (!token.IsValid)
                return _pptPresentationEndTask;

            _activePptSessionToken = token;
            _pptPresentationEndRequested = true;
            LogHelper.WriteLogToFile(
                $"[PPT] 会话结束请求: manager={_pptManager?.GetType().Name ?? "none"},kind={token.Kind}, generation={token.Generation}, reason={reason}," +
                $"phase={PptLifecyclePhase},uiMode={IsInPPTPresentationMode},folded={isFloatingBarFolded}",
                LogHelper.LogType.Trace);
            _pptPresentationEndTask = FinishPowerPointPresentationAsync(
                token,
                payload,
                reason);
            return _pptPresentationEndTask;
        }

        private async Task FinishPowerPointPresentationAsync(
            PptPresentationSessionToken token,
            object payload,
            PptPresentationEndReason reason)
        {
            try
            {
                Task beginTask = _pptPresentationBeginTask;
                if (beginTask != null && !beginTask.IsCompleted)
                {
                    try { await beginTask; }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile(
                            $"[PPT] 等待开始会话收尾失败: {ex.Message}",
                            LogHelper.LogType.Warning);
                    }
                }

                if (_pptPresentationLifecycle.IsCurrent(token))
                {
                    await FinalizePowerPointPresentationCoreAsync(payload, reason);
                }
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[PPT] 放映结束会话收尾失败 ({reason}): {ex}",
                    LogHelper.LogType.Error);
            }
            finally
            {
                EnsurePowerPointPresentationIdleUi();
                _pptPresentationUiActive = false;
                _pptPresentationEndRequested = false;
                _activePptSessionToken = default;
                if (_pptPresentationLifecycle.TryCompleteEnd(token, out var pendingBegin) &&
                    pendingBegin.HasValue)
                {
                    LogHelper.WriteLogToFile(
                        $"[PPT] 会话已结束，接续排队中的下一次放映: {pendingBegin.Value.PresentationKey}",
                        LogHelper.LogType.Info);
                    ReplayPendingPresentationBegin(pendingBegin.Value);
                }
                else
                {
                    LogHelper.WriteLogToFile(
                        $"[PPT] 会话已结束，状态回到 Idle: generation={token.Generation},folded={isFloatingBarFolded}",
                        LogHelper.LogType.Trace);
                }
            }
        }

        private void EnsurePowerPointPresentationIdleUi()
        {
            if (!IsInPPTPresentationMode && !ArePPTControlsVisible) return;

            try
            {
                _pptUIManager?.UpdateSlideShowStatus(false);
                _pptUIManager?.UpdateSidebarExitButtons(false);
                HideFloatingBarExitPPTBtn();
                ApplyFloatingBarMenuOpacity();
                CheckMainWindowVisibility();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[PPT] 放映空闲态兜底恢复失败: {ex}",
                    LogHelper.LogType.Error);
            }
        }

        private void ReplayPendingPresentationBegin(PptPendingPresentationBegin pendingBegin)
        {
            switch (pendingBegin.Kind)
            {
                case PptPresentationKind.PowerPoint:
                    RequestPowerPointPresentationBegin(pendingBegin.Payload);
                    break;
                case PptPresentationKind.External:
                    RequestExternalPresentationBegin(
                        pendingBegin.PresentationKey,
                        pendingBegin.Payload);
                    break;
            }
        }

        internal bool BeginExternalPresentationSession(
            string sessionKey,
            int currentPage,
            int pageCount,
            Action applyAdditionalUi)
        {
            if (!Dispatcher.CheckAccess())
            {
                return Dispatcher.Invoke(() => BeginExternalPresentationSession(
                    sessionKey,
                    currentPage,
                    pageCount,
                    applyAdditionalUi));
            }

            var request = new ExternalPresentationBeginRequest
            {
                SessionKey = sessionKey ?? string.Empty,
                CurrentPage = currentPage,
                PageCount = pageCount,
                ApplyAdditionalUi = applyAdditionalUi
            };
            if (!_pptPresentationLifecycle.TryBegin(
                    PptPresentationKind.External,
                    request.SessionKey,
                    request,
                    out var token))
            {
                return false;
            }

            return ActivateExternalPresentationSession(request, token);
        }

        internal Task EndExternalPresentationSessionAsync(
            string sessionKey,
            Action cleanupAdditionalUi)
        {
            if (!Dispatcher.CheckAccess())
            {
                return Dispatcher.InvokeAsync(
                        () => EndExternalPresentationSessionAsync(sessionKey, cleanupAdditionalUi))
                    .Task.Unwrap();
            }

            if (_pptPresentationLifecycle.Kind != PptPresentationKind.External ||
                !string.Equals(
                    _pptPresentationLifecycle.PresentationKey,
                    sessionKey,
                    StringComparison.Ordinal))
            {
                return Task.CompletedTask;
            }

            if (!_pptPresentationLifecycle.TryEnd(out var token))
                return _pptPresentationEndTask;

            _activePptSessionToken = token;
            _pptPresentationEndRequested = true;
            _pptPresentationEndTask = FinishExternalPresentationSessionAsync(
                token,
                cleanupAdditionalUi);
            return _pptPresentationEndTask;
        }

        private void RequestExternalPresentationBegin(string sessionKey, object payload)
        {
            if (payload is not ExternalPresentationBeginRequest request) return;

            if (!_pptPresentationLifecycle.TryBegin(
                    PptPresentationKind.External,
                    sessionKey,
                    request,
                    out var token))
            {
                return;
            }

            ActivateExternalPresentationSession(request, token);
        }

        private bool ActivateExternalPresentationSession(
            ExternalPresentationBeginRequest request,
            PptPresentationSessionToken token)
        {
            try
            {
                _activePptSessionToken = token;
                _pptPresentationEndRequested = false;
                _pptPresentationUiActive = true;
                IsInPPTPresentationMode = true;
                ArePPTControlsVisible = true;
                _pptUIManager?.UpdateSlideShowStatus(
                    true,
                    request.CurrentPage,
                    request.PageCount);
                request.ApplyAdditionalUi?.Invoke();
                _pptPresentationLifecycle.TryActivate(token);
                LogHelper.WriteLogToFile(
                    $"[PPT] 外部演示源会话开始: generation={token.Generation}, source={request.SessionKey}",
                    LogHelper.LogType.Info);
                return true;
            }
            catch (Exception ex)
            {
                _pptPresentationLifecycle.AbortStart(token);
                _pptPresentationUiActive = false;
                _activePptSessionToken = default;
                EnsurePowerPointPresentationIdleUi();
                LogHelper.WriteLogToFile(
                    $"[PPT] 外部演示源会话启动失败: {ex}",
                    LogHelper.LogType.Error);
                return false;
            }
        }

        private async Task FinishExternalPresentationSessionAsync(
            PptPresentationSessionToken token,
            Action cleanupAdditionalUi)
        {
            try
            {
                IsInPPTPresentationMode = false;
                ArePPTControlsVisible = false;
                cleanupAdditionalUi?.Invoke();
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[PPT] 外部演示源会话结束失败: {ex}",
                    LogHelper.LogType.Error);
            }
            finally
            {
                try
                {
                    _pptUIManager?.UpdateSlideShowStatus(false);
                    _pptUIManager?.HideAllNavigationPanels();
                    UpdatePPTTimeCapsuleVisibility();
                    UpdatePPTQuickPanelVisibility();
                    UpdateToolbarComponentVisibility();
                }
                catch (Exception ex)
                {
                    LogHelper.WriteLogToFile(
                        $"[PPT] 外部演示源 UI 恢复失败: {ex}",
                        LogHelper.LogType.Error);
                }

                _pptPresentationUiActive = false;
                _pptPresentationEndRequested = false;
                _activePptSessionToken = default;
                if (_pptPresentationLifecycle.TryCompleteEnd(token, out var pendingBegin) &&
                    pendingBegin.HasValue)
                {
                    ReplayPendingPresentationBegin(pendingBegin.Value);
                }
                else
                {
                    LogHelper.WriteLogToFile(
                        $"[PPT] 外部演示源会话已结束: generation={token.Generation}",
                        LogHelper.LogType.Info);
                }
            }
        }

        private string ResolvePresentationKey(object payload)
        {
            try
            {
                if (payload is PPTState state)
                {
                    return state.PresentationFullName ?? state.PresentationName ?? string.Empty;
                }

                Presentation presentation = payload as Presentation ??
                    (payload as SlideShowWindow)?.Presentation;
                if (presentation != null)
                {
                    return presentation.FullName ?? presentation.Name ?? string.Empty;
                }

                return _pptManager?.GetPresentationPath()
                    ?? _pptManager?.GetPresentationName()
                    ?? string.Empty;
            }
            catch (COMException)
            {
                return _pptManager?.GetPresentationName() ?? string.Empty;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[PPT] 读取演示文稿会话标识失败: {ex.Message}",
                    LogHelper.LogType.Trace);
                return string.Empty;
            }
        }
    }
}
