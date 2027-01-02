using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using System.Windows.Ink;
using System.Windows.Input;
using Ink_Canvas;
using Ink_Canvas.Helpers;
using static InkCanvas.FloatingBar.Tests.Frames;

namespace InkCanvas.FloatingBar.Tests
{
    internal sealed partial class Scenarios
    {
        private async Task PptAutoFoldCases()
        {
            await Case("PPT auto-fold: COM event reaches toolbar and protects annotation", () => ComBooth(false));
            await Case("PPT auto-fold: queued timer rechecks manager state", () => ComBooth(true));
            await Case("PPT auto-fold: disabling protection restores booth policy", () => ComBooth(false, protect: false));
            await Case("PPT auto-fold: PPT own fold policy takes priority", () => ComBooth(false, foldInPpt: true));
            await Case("PPT auto-fold: protection works with logging disabled", () => ComBooth(false, log: false));
            await Case("PPT auto-fold: COM begin while booth fold is in progress", () => ComBooth(false, animated: true));
            await Case("PPT auto-fold: Agent pipe event reaches production UI", () => ComBooth(false, agent: true));
            await Case("PPT auto-fold: Agent joins already running show", () => ComBooth(false, agent: true, alreadyRunning: true));
        }

        // Inject only the Office callback, not the derived manager/UI state. InitializePPTManagers
        // supplies the actual adapter subscriptions and UI-thread dispatch used by the application.
        // This does not exercise Office COM delivery or identify a real third-party window.
        private async Task ComBooth(bool queued, bool protect = true, bool foldInPpt = false, bool log = true, bool animated = false, bool agent = false, bool alreadyRunning = false)
        {
            await Prepare(animated: animated);
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            var ppt = MainWindow.Settings.PowerPointSettings;
            var previousAutomation = MainWindow.Settings.Automation;
            var previousLog = MainWindow.Settings.Advanced.IsLogEnabled;
            MainWindow.Settings.Advanced.IsLogEnabled = log;
            var previousMode = ppt.PPTLinkMode;
            var previousSave = ppt.IsAutoSaveStrokesInPowerPoint;
            var modelField = typeof(MainWindow).GetField("_windowOverviewModel", flags);
            var previousModel = modelField.GetValue(_window);
            using var model = new WindowOverviewModel();
            // Keep real desktop scans from replacing the synthetic booth mid-scenario.
            // DisposeAsync also waits for an already-running scan before installing the snapshot.
            await ((Timer)typeof(WindowOverviewModel).GetField("_updateTimer", flags).GetValue(model)).DisposeAsync();
            modelField.SetValue(_window, model);
            var windowsField = typeof(WindowOverviewModel).GetField("_windows", flags);
            var tick = typeof(MainWindow).GetMethod("timerCheckAutoFold_Elapsed", flags);
            var drawing = typeof(MainWindow).GetField("drawingAttributes", flags);
            var previousDrawing = drawing.GetValue(_window);
            drawing.SetValue(_window, _window.inkCanvas.DefaultDrawingAttributes);
            MainWindow.Settings.Automation = Newtonsoft.Json.JsonConvert.DeserializeObject<Automation>(protect
                ? "{}" : "{\"ignoreBackgroundAutoFoldDuringPpt\":false}");
            MainWindow.Settings.Automation.IsAutoFoldInEasiCamera = true;
            MainWindow.Settings.Automation.IsAutoFoldInPPTSlideShow = foldInPpt;
            ppt.PPTLinkMode = PPTLinkMode.Com;
            ppt.IsAutoSaveStrokesInPowerPoint = false;
            _window.InitializePPTManagers();
            using var peer = agent ? new PresentationPeer(alreadyRunning) : null;
            PPTAgentLinkManager agentManager = null;
            object manager = null;
            MethodInfo begin = null, end = null;
            if (agent)
            {
                // Replace only construction; subscriptions are the same method used at startup.
                _window.PPTManager.Dispose();
                agentManager = new PPTAgentLinkManager(peer.PipeName);
                typeof(MainWindow).GetField("_pptManager", flags).SetValue(_window, agentManager);
                typeof(MainWindow).GetMethod("SubscribePPTManagerEvents", flags).Invoke(_window, null);
            }
            else
            {
                manager = typeof(ComPPTLinkManager).GetField("_inner", flags).GetValue(_window.PPTManager);
                begin = typeof(PPTManager).GetMethod("OnSlideShowBegin", flags);
                end = typeof(PPTManager).GetMethod("OnSlideShowEnd", flags);
            }
            async Task Begin()
            {
                if (agent) await peer.Begin(agentManager);
                else await Task.Run(() => begin.Invoke(manager, new object[] { null }));
            }
            async Task End()
            {
                if (agent) peer.Publisher.RaiseEvent(InkCanvasPPTAgent.Contracts.PPTEvents.SlideShowEnd, PresentationPeer.State(false));
                else await Task.Run(() => end.Invoke(manager, new object[] { null }));
            }
            windowsField.SetValue(model, new List<WindowInfo>
            {
                new WindowInfo { Handle = new IntPtr(1), ProcessName = "EasiCamera", IsVisible = true, IsFullScreen = true }
            });
            try
            {
                if (queued)
                {
                    using var posted = new ManualResetEventSlim();
                    var worker = new Thread(() => tick.Invoke(_window, new object[] { null, null }));
                    DispatcherHookEventHandler onPosted = (_, e) =>
                    {
                        if (Thread.CurrentThread == worker) posted.Set();
                    };
                    _window.Dispatcher.Hooks.OperationPosted += onPosted;
                    try
                    {
                        worker.Start();
                        Check(posted.Wait(Deadline), "timer did not queue its UI read");
                        // The COM manager recognizes the show before the queued fold decision runs.
                        begin.Invoke(manager, new object[] { null });
                    }
                    finally { _window.Dispatcher.Hooks.OperationPosted -= onPosted; }
                    await Until("queued timer completed", () => !worker.IsAlive);
                }
                else
                {
                    tick.Invoke(_window, new object[] { null, null });
                    if (animated)
                        Check(_window.isFloatingBarFolded && !Idle, "booth fold must still be running at COM begin");
                    else await Until("booth folds before PPT", () => Idle && _window.isFloatingBarFolded);
                    await Begin();
                }
                if (protect) tick.Invoke(_window, new object[] { null, null });
                await Until("presentation event activates PPT", () =>
                    _window.PptLifecyclePhase == PptPresentationPhase.Active && Idle && _window.isFloatingBarFolded == foldInPpt);
                if (!protect || foldInPpt)
                {
                    tick.Invoke(_window, new object[] { null, null });
                    await Until("PPT or unprotected booth folds", () => Idle && _window.isFloatingBarFolded);
                    return;
                }
                var stroke = new Stroke(new StylusPointCollection { new StylusPoint(20, 20), new StylusPoint(40, 40) });
                _window.inkCanvas.Strokes.Add(stroke);
                var history = (TimeMachine)typeof(MainWindow).GetField("timeMachine", flags).GetValue(_window);
                if (!history.CanUndo) history.CommitStrokeUserInputHistory(new StrokeCollection { stroke });
                var savedHistory = history.ExportTimeMachineHistory();
                if (agent)
                {
                    var delivered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                    void OnBegin(object _) => delivered.TrySetResult(true);
                    agentManager.SlideShowBegin += OnBegin;
                    try
                    {
                        peer.Publisher.RaiseEvent(InkCanvasPPTAgent.Contracts.PPTEvents.SlideShowBegin, PresentationPeer.State(true));
                        await delivered.Task.WaitAsync(Deadline);
                    }
                    finally { agentManager.SlideShowBegin -= OnBegin; }
                }
                else await Task.Run(() => begin.Invoke(manager, new object[] { null }));
                await System.Windows.Threading.Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(_window.inkCanvas.Strokes.Contains(stroke) &&
                    System.Linq.Enumerable.SequenceEqual(savedHistory, history.ExportTimeMachineHistory()),
                    "duplicate begin discarded ink or undo history");
                _window.SetAnnotationModeFromAutomation(true);
                for (int i = 0; i < 3; i++)
                {
                    tick.Invoke(_window, new object[] { null, null });
                    await Hold("PPT stays expanded above booth", () =>
                        Check(!_window.isFloatingBarFolded && _window.IsAnnotating && _window.inkCanvas.Strokes.Contains(stroke),
                            "booth timer folded the toolbar or disrupted annotation after the presentation event"));
                }
                await _window.FoldFloatingBarByUser(instant: true).WaitAsync(Deadline);
                tick.Invoke(_window, new object[] { null, null });
                Check(_window.isFloatingBarFolded, "PPT protection overrode manual fold");
                await _window.UnFoldFloatingBarByUser().WaitAsync(Deadline);
                tick.Invoke(_window, new object[] { null, null });
                await Hold("manual unfold survives booth", () => Check(!_window.isFloatingBarFolded, "manual unfold was lost"));
                await End();
                await Until("presentation end returns to Idle", () => _window.PptLifecyclePhase == PptPresentationPhase.Idle && Idle);
                tick.Invoke(_window, new object[] { null, null });
                await Until("booth rules resume", () => Idle && _window.isFloatingBarFolded);
            }
            finally
            {
                if (_window.PptLifecyclePhase != PptPresentationPhase.Idle)
                {
                    await End();
                    await Until("fixture presentation ends", () => _window.PptLifecyclePhase == PptPresentationPhase.Idle);
                }
                modelField.SetValue(_window, previousModel);
                typeof(MainWindow).GetMethod("DisposePPTManagers", flags).Invoke(_window, new object[] { false });
                drawing.SetValue(_window, previousDrawing);
                MainWindow.Settings.Automation = previousAutomation;
                MainWindow.Settings.Advanced.IsLogEnabled = previousLog;
                ppt.PPTLinkMode = previousMode;
                ppt.IsAutoSaveStrokesInPowerPoint = previousSave;
            }
        }
    }
}
