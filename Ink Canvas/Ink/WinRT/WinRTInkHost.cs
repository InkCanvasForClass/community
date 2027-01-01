using Ink_Canvas.Helpers;
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using Windows.UI.Input.Inking;
using Windows.UI.Input.Inking.Core;
using Windows.UI.Core;
using global::Windows.Foundation;

namespace Ink_Canvas.Ink.WinRT
{
    /// <summary>
    /// Owns the OS InkPresenter (created and serviced on the IInkDesktopHost ink thread),
    /// the CoreInkIndependentInputSource pre-input gate, the InkSynchronizer custom-drying
    /// handshake, and the DirectComposition commit-request handler.
    ///
    /// All InkPresenter access is marshaled onto the ink thread through IInkDesktopHost
    /// work items (the presenter is thread-affine to that thread, per the WinUI3 InkCanvas
    /// pattern). StrokeEnded fires on the ink thread; StrokeCollected/StrokeEnded completion is
    /// represented by StrokesCollected, where BeginDry + point snapshot happen there, then the
    /// agile InkPoint snapshot is marshaled to the UI thread where the MainWindow materializes
    /// the WPF Stroke. EndDry is deferred until the WPF stroke is committed.
    /// </summary>
    internal sealed class WinRTInkHost : IDisposable
    {
        private readonly object _startSync = new object();
        private IInkDesktopHost _host;
        private InkPresenter _presenter;
        private IInkPresenterDesktop _presenterDesktop;
        private InkSynchronizer _inkSynchronizer;
        private CoreInkIndependentInputSource _independentInput;
        private readonly object _inkThreadIdSync = new object();
        private int _inkThreadId;

        private readonly WetInkOverlayWindow _overlay;
        private InkCommitRequestHandler _commitHandler;
        private readonly WinRTInkInputGate _inputGate;
        private volatile WinRTInkConfig _activeConfig;
        private bool _lastWetIgnorePressure;

        // Keep event handler delegates alive (GC root).
        private TypedEventHandler<CoreInkIndependentInputSource, PointerEventArgs> _onPointerPressing;
        private TypedEventHandler<CoreInkIndependentInputSource, PointerEventArgs> _onPointerMoving;
        private TypedEventHandler<CoreInkIndependentInputSource, PointerEventArgs> _onPointerReleasing;
        private TypedEventHandler<CoreInkIndependentInputSource, PointerEventArgs> _onPointerLost;
        private TypedEventHandler<CoreInkIndependentInputSource, PointerEventArgs> _onPointerExiting;
        private TypedEventHandler<InkStrokeInput, PointerEventArgs> _onStrokeEnded;
        private TypedEventHandler<InkStrokeInput, PointerEventArgs> _onStrokeCanceled;
        private TypedEventHandler<InkPresenter, InkStrokesCollectedEventArgs> _onStrokesCollected;

        private bool _disposed;

        public WinRTInkHost(
            WetInkOverlayWindow overlay,
            WinRTInkInputGate inputGate)
        {
            _overlay = overlay ?? throw new ArgumentNullException(nameof(overlay));
            _inputGate = inputGate ?? throw new ArgumentNullException(nameof(inputGate));
        }

        public InkPresenter Presenter => _presenter;

        public bool IsInkThread
        {
            get
            {
                int id;
                lock (_inkThreadIdSync) { id = _inkThreadId; }
                return id != 0 && id == Environment.CurrentManagedThreadId;
            }
        }

        /// <summary>
        /// CoCreates the host and queues the OS presenter creation on the ink thread.
        /// Blocks until the presenter is ready (or fails). UI thread only.
        /// </summary>
        public void Start(IntPtr ownerHwnd, WinRTInkConfig config)
        {
            if (ownerHwnd == IntPtr.Zero)
                throw new ArgumentOutOfRangeException(nameof(ownerHwnd));
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            EnsureNotDisposed();

            lock (_startSync)
            {
                if (_presenter != null)
                    return;

                _overlay.EnsureCreated();
                _commitHandler = new InkCommitRequestHandler(_overlay.CompositionDevice);
                _host = InkDesktopHostInterop.CreateHost();

                using (var ready = new ManualResetEventSlim(false))
                {
                    Exception threadError = null;
                    QueueWorkItemCore(() =>
                    {
                        try
                        {
                            InitializeOnInkThread(config);
                        }
                        catch (Exception ex)
                        {
                            threadError = ex;
                        }
                        finally
                        {
                            ready.Set();
                        }
                    });

                    if (!ready.Wait(TimeSpan.FromSeconds(5)))
                        throw new TimeoutException("WinRT ink presenter failed to initialize on the ink thread.");
                    if (threadError != null)
                        throw new InvalidOperationException(
                            "WinRT ink presenter failed to initialize.",
                            threadError);
                }

                LogHelper.WriteLogToFile(
                    $"[WinRTInk] Presenter 已就绪: inkThread={_inkThreadId}, 尺寸={config.WidthPx}x{config.HeightPx}px",
                    LogHelper.LogType.Info);
            }
        }

        private void InitializeOnInkThread(WinRTInkConfig config)
        {
            lock (_inkThreadIdSync) { _inkThreadId = Environment.CurrentManagedThreadId; }

            var riid = InkDesktopHostInterop.IidInkPresenterDesktop;
            CheckHr(_host.CreateInkPresenter(ref riid, out var presenterDesktopObject), "CreateInkPresenter");
            var presenterDesktop = (IInkPresenterDesktop)presenterDesktopObject;
            // Wrap the raw IUnknown into the projected InkPresenter (CsWinRT canonical path:
            // MarshalInspectable<T>.FromAbi creates a projected RCW from the ABI pointer;
            // release the temporary GetIUnknownForObject reference after wrapping). The
            // projected type exposes the WinRT surface (attributes, custom drying, StrokeInput);
            // IInkPresenterDesktop stays for desktop-only calls.
            var presenterIUnknown = Marshal.GetIUnknownForObject(presenterDesktopObject);
            try
            {
                _presenter = global::WinRT.MarshalInspectable<InkPresenter>.FromAbi(presenterIUnknown);
            }
            finally
            {
                Marshal.Release(presenterIUnknown);
            }
            _presenterDesktop = presenterDesktop;
            // Supply the IDCompositionDevice3 required for custom drying; the commit handler below
            // commits this same device when the presenter requests a wet-ink composition update.
            // Vortice wrappers pass as raw pointers: marshaling the managed wrapper as IUnknown
            // would create a CCW whose QI for the DComp interfaces fails with E_NOINTERFACE.
            CheckHr(
                presenterDesktop.SetRootVisual(
                    _overlay.RootVisual?.NativePointer ?? IntPtr.Zero,
                    _overlay.CompositionDevice3?.NativePointer ?? IntPtr.Zero),
                "SetRootVisual");

            _activeConfig = config;
            _presenter.InputDeviceTypes = CoreInputDeviceTypes.Mouse | CoreInputDeviceTypes.Pen | CoreInputDeviceTypes.Touch;
            _presenter.InputProcessingConfiguration.Mode = InkInputProcessingMode.Inking;
            _presenter.InputProcessingConfiguration.RightDragAction = InkInputRightDragAction.LeaveUnprocessed;
            var initialAttributes = config.ToInkDrawingAttributes();
            _lastWetIgnorePressure = initialAttributes.IgnorePressure;
            _presenter.UpdateDefaultDrawingAttributes(initialAttributes);
            _inputGate.OnPrepareInkAttributes = EnsureWetAttributesForPointer;

            _inkSynchronizer = _presenter.ActivateCustomDrying();
            // Custom drying is required before the WinRT multiple-pointer configuration.
            // Without this call the presenter keeps its default SimpleSinglePointer policy,
            // so only the primary touch contact can become an InkStroke.
            _presenter.SetPredefinedConfiguration(
                InkPresenterPredefinedConfiguration.SimpleMultiplePointer);
            // The commit handler is our own ComImport object (a real CCW), so passing the
            // managed instance as UnmanagedType.Interface marshals it correctly.
            CheckHr(presenterDesktop.SetCommitRequestHandler(_commitHandler), "SetCommitRequestHandler");

            _independentInput = CoreInkIndependentInputSource.Create(_presenter);
            _onPointerPressing = (s, e) => _inputGate.OnPointerPressing(s, e);
            _onPointerMoving = (s, e) => _inputGate.OnPointerMoving(s, e);
            _onPointerReleasing = (s, e) => _inputGate.OnPointerReleasing(s, e);
            _onPointerLost = (s, e) => _inputGate.OnPointerLost(s, e);
            _onPointerExiting = (s, e) => _inputGate.OnPointerExiting(s, e);
            _independentInput.PointerPressing += _onPointerPressing;
            _independentInput.PointerMoving += _onPointerMoving;
            _independentInput.PointerReleasing += _onPointerReleasing;
            _independentInput.PointerLost += _onPointerLost;
            _independentInput.PointerExiting += _onPointerExiting;

            _onStrokeEnded = (s, e) => { _inputGate.OnStrokeEnded(s, e); };
            _onStrokeCanceled = (s, e) => { _inputGate.OnStrokeCanceled(s, e); };
            _presenter.StrokeInput.StrokeEnded += _onStrokeEnded;
            _presenter.StrokeInput.StrokeCanceled += _onStrokeCanceled;

            _onStrokesCollected = (s, e) =>
            {
                // Stroke collection is finalized before this event. BeginDry must run on the
                // presenter thread and must happen before EndDry; InkStroke itself is agile, so
                // snapshot only the points before returning to the UI thread.
                try
                {
                    var strokes = BeginDry();
                    var snapshot = SnapshotStrokes(strokes);
                    _overlay.InvokeOnUiThread(() =>
                    {
                        try { OnDryAvailable?.Invoke(snapshot); }
                        catch (Exception ex)
                        {
                            try { OnDryFailed?.Invoke(ex); } catch (Exception inner)
                            {
                                LogHelper.WriteLogToFile($"[WinRTInk] 干墨回调异常后，失败通知也未能送达（将无法回退到旧墨迹）: {inner.Message}", LogHelper.LogType.Info);
                            }
                        }
                    });
                }
                catch (Exception ex)
                {
                    // BeginDry may have succeeded while point snapshot failed. This handler is
                    // still on the ink thread, so end the batch synchronously before reporting
                    // the failure to the UI.
                    try { _inkSynchronizer?.EndDry(); } catch (Exception inner)
                    {
                        LogHelper.WriteLogToFile($"[WinRTInk] BeginDry 失败后 EndDry 收尾也失败（墨迹批次可能悬挂）: {inner.Message}", LogHelper.LogType.Info);
                    }
                    _overlay.InvokeOnUiThread(() =>
                    {
                        try { OnDryFailed?.Invoke(ex); } catch (Exception inner)
                        {
                            LogHelper.WriteLogToFile($"[WinRTInk] 干墨失败通知未能送达 UI 线程: {inner.Message}", LogHelper.LogType.Info);
                        }
                    });
                }
            };
            _presenter.StrokesCollected += _onStrokesCollected;

            CheckHr(
                presenterDesktop.SetSize(
                    Math.Max(1, config.WidthPx),
                    Math.Max(1, config.HeightPx)),
                "SetSize");

            // Commit the root visual + initial presenter size so the first wet stroke has a target.
            var compositionDevice = _overlay.CompositionDevice;
            if (compositionDevice == null || compositionDevice.NativePointer == IntPtr.Zero)
            {
                throw new InvalidOperationException(
                    "[WinRTInk] Composition device is unavailable; the hosted DComp visual was released.");
            }
            compositionDevice.Commit().CheckError();
        }

        /// <summary>
        /// Queue a fire-and-forget work item on the ink thread. The callback receives the
        /// OS presenter once it exists; null-safe before/after lifecycle.
        /// </summary>
        public void RunOnInkThread(Action<InkPresenter> action)
        {
            EnsureNotDisposed();
            if (_host == null)
                return;
            var presenter = _presenter;
            if (presenter == null)
                return;

            QueueWorkItemCore(() =>
            {
                // Re-read inside the ink thread: Start may have completed by now.
                var local = _presenter;
                if (local != null)
                    action(local);
            });
        }

        public void UpdateConfig(WinRTInkConfig config)
        {
            if (config == null)
                throw new ArgumentNullException(nameof(config));
            _activeConfig = config;
            RunOnInkThread(p =>
            {
                var attrs = config.ToInkDrawingAttributes();
                _lastWetIgnorePressure = attrs.IgnorePressure;
                p.UpdateDefaultDrawingAttributes(attrs);
            });
        }

        public void UpdateDrawingAttributes(InkDrawingAttributes attributes)
        {
            if (attributes == null)
                throw new ArgumentNullException(nameof(attributes));
            RunOnInkThread(p =>
            {
                _lastWetIgnorePressure = attributes.IgnorePressure;
                p.UpdateDefaultDrawingAttributes(attributes);
            });
        }

        private void EnsureWetAttributesForPointer(
            global::Windows.Devices.Input.PointerDeviceType device,
            float rawPressure)
        {
            var presenter = _presenter;
            var config = _activeConfig;
            if (presenter == null || config == null)
                return;

            var desiredIgnorePressure = WinRTInkConfig.ResolveWetIgnorePressure(config, device, rawPressure);
            if (desiredIgnorePressure == _lastWetIgnorePressure)
                return;

            _lastWetIgnorePressure = desiredIgnorePressure;
            presenter.UpdateDefaultDrawingAttributes(
                config.ToInkDrawingAttributes(ignorePressureOverride: desiredIgnorePressure));
        }

        public void SetSize(float widthPx, float heightPx)
        {
            var w = Math.Max(1f, widthPx);
            var h = Math.Max(1f, heightPx);
            RunOnInkThread(p =>
            {
                _presenterDesktop?.SetSize(w, h).ThrowIfFailed();
            });
        }

        public void SetInputEnabled(bool enabled)
        {
            RunOnInkThread(p => p.IsInputEnabled = enabled);
        }

        /// <summary>
        /// Synchronously dry a batch of wet strokes on the ink thread. Must only be called
        /// from the ink thread (StrokeEnded handler / BeginDry callback). Returns null when
        /// not on the ink thread (defensive).
        /// </summary>
        public System.Collections.Generic.IReadOnlyList<InkStroke> BeginDry()
        {
            if (!IsInkThread || _inkSynchronizer == null)
                return null;
            return _inkSynchronizer.BeginDry();
        }

        /// <summary>
        /// Queue EndDry on the ink thread. Must be called exactly once per BeginDry, even
        /// when the dry batch was empty or discarded (frozen page).
        /// </summary>
        public void QueueEndDry(Action completed = null)
        {
            if (_host == null || _presenter == null)
            {
                completed?.Invoke();
                return;
            }

            RunOnInkThread(_ =>
            {
                try
                {
                    _inkSynchronizer?.EndDry();
                }
                finally
                {
                    completed?.Invoke();
                }
            });
        }

        /// <summary>Cancel all currently wet strokes by disengaging the input gate (subsequent
        /// moving/releasing events are marked Handled). The presenter drops them.</summary>
        public void CancelActiveStrokes()
        {
            _inputGate.CancelActiveStrokes();
        }

        /// <summary>
        /// Raised on the UI thread after BeginDry on the ink thread, with the agile InkPoint
        /// snapshot for the strokes that just went dry. Exactly one BeginDry is in flight at a
        /// time (the ink presenter does not raise a new StrokeEnded until EndDry).
        /// </summary>
        public Action<IReadOnlyList<IReadOnlyList<InkPoint>>> OnDryAvailable { get; set; }

        /// <summary>Raised on the UI thread when BeginDry fails; the app should fall back.</summary>
        public Action<Exception> OnDryFailed { get; set; }

        private static IReadOnlyList<IReadOnlyList<InkPoint>> SnapshotStrokes(
            IReadOnlyList<InkStroke> strokes)
        {
            if (strokes == null || strokes.Count == 0)
                return Array.Empty<IReadOnlyList<InkPoint>>();

            var list = new List<IReadOnlyList<InkPoint>>(strokes.Count);
            foreach (var stroke in strokes)
            {
                if (stroke == null)
                    continue;
                // InkStroke is agile; GetInkPoints is safe from the ink thread. Capture into a
                // plain array so the UI thread never touches the thread-affine stroke object.
                var pts = stroke.GetInkPoints();
                var copy = new InkPoint[pts.Count];
                for (var i = 0; i < pts.Count; i++)
                    copy[i] = pts[i];
                list.Add(copy);
            }
            return list;
        }

        private void QueueWorkItemCore(Action action)
        {
            var item = new ManagedInkWorkItem(() =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    return Marshal.GetHRForException(ex);
                }
                return 0;
            });
            _host.QueueWorkItem(item).ThrowIfFailed();
        }

        /// <summary>
        /// Checks an HRESULT from the ink-thread presenter setup, tagging the failure with the
        /// exact COM call so runtime logs pinpoint which handshake step failed on which machine.
        /// </summary>
        private static void CheckHr(int hr, string step)
        {
            if (hr < 0)
                throw new InvalidOperationException(
                    $"[WinRTInk] {step} failed with HRESULT 0x{hr:X8}.");
            if (hr != 0)
                Marshal.ThrowExceptionForHR(hr);
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            lock (_startSync)
            {
                var host = _host;
                var independentInput = _independentInput;
                var presenter = _presenter;
                var presenterDesktop = _presenterDesktop;
                var onPointerPressing = _onPointerPressing;
                var onPointerMoving = _onPointerMoving;
                var onPointerReleasing = _onPointerReleasing;
                var onPointerLost = _onPointerLost;
                var onPointerExiting = _onPointerExiting;
                var onStrokeEnded = _onStrokeEnded;
                var onStrokeCanceled = _onStrokeCanceled;
                var onStrokesCollected = _onStrokesCollected;

                void TeardownOnInkThread()
                {
                    _inputGate.OnPrepareInkAttributes = null;
                    if (independentInput != null)
                    {
                        try
                        {
                            independentInput.PointerPressing -= onPointerPressing;
                            independentInput.PointerMoving -= onPointerMoving;
                            independentInput.PointerReleasing -= onPointerReleasing;
                            independentInput.PointerLost -= onPointerLost;
                            independentInput.PointerExiting -= onPointerExiting;
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[WinRTInk] 取消输入源事件订阅失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                    }

                    if (presenter != null)
                    {
                        try
                        {
                            presenter.StrokeInput.StrokeEnded -= onStrokeEnded;
                            presenter.StrokeInput.StrokeCanceled -= onStrokeCanceled;
                            presenter.StrokesCollected -= onStrokesCollected;
                        }
                        catch (Exception ex)
                        {
                            LogHelper.WriteLogToFile($"[WinRTInk] 取消 Presenter 事件订阅失败: {ex.Message}", LogHelper.LogType.Info);
                        }
                    }

                    if (presenterDesktop != null)
                    {
                        try { presenterDesktop.SetCommitRequestHandler(null); } catch { }
                        try { presenterDesktop.SetRootVisual(IntPtr.Zero, IntPtr.Zero); } catch { }
                        try
                        {
                            if (Marshal.IsComObject(presenterDesktop))
                                Marshal.FinalReleaseComObject(presenterDesktop);
                        }
                        catch { }
                    }
                }

                if (host != null && !IsInkThread && _inkThreadId != 0)
                {
                    using var done = new ManualResetEventSlim(false);
                    try
                    {
                        QueueWorkItemCore(() =>
                        {
                            try { TeardownOnInkThread(); }
                            finally { done.Set(); }
                        });
                        done.Wait(TimeSpan.FromSeconds(2));
                    }
                    catch
                    {
                        TeardownOnInkThread();
                    }
                }
                else
                {
                    TeardownOnInkThread();
                }

                _independentInput = null;
                _presenter = null;
                _presenterDesktop = null;
                _onPointerPressing = null;
                _onPointerMoving = null;
                _onPointerReleasing = null;
                _onPointerLost = null;
                _onPointerExiting = null;
                _onStrokeEnded = null;
                _onStrokeCanceled = null;
                _onStrokesCollected = null;
                _inkSynchronizer = null;
                _commitHandler = null;

                if (host != null)
                {
                    try { Marshal.FinalReleaseComObject(host); }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[WinRTInk] 释放 InkDesktopHost COM 对象失败: {ex.Message}", LogHelper.LogType.Info);
                    }
                    _host = null;
                }
            }
        }

        private void EnsureNotDisposed()
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(WinRTInkHost));
        }
    }

    internal static class HResultExtensions
    {
        public static void ThrowIfFailed(this int hr)
        {
            Marshal.ThrowExceptionForHR(hr);
        }
    }
}
