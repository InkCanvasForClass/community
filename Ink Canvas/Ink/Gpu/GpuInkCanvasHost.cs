using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Ink_Canvas.Helpers;
using Vortice;

namespace Ink_Canvas.Ink.Gpu
{
    /// <summary>
    /// Attaches a <see cref="GpuInkD3D11Engine"/> to a WPF <see cref="InkCanvas"/> by detaching
    /// <c>InkPresenter._renderer.Strokes</c> from CPU tessellation while keeping
    /// <see cref="InkCanvas.Strokes"/>, hit-testing, erasing, selection, dynamic wet ink,
    /// children, TimeMachine, and UInk intact.
    /// </summary>
    internal sealed class GpuInkCanvasHost : IDisposable
    {
        private const BindingFlags NonPublicInstance = BindingFlags.Instance | BindingFlags.NonPublic;
        private const BindingFlags AnyInstance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        private readonly InkCanvas _inkCanvas;
        private readonly InkPresenter _inkPresenter;
        private readonly object _renderer;
        private readonly PropertyInfo _rendererStrokesProp;
        private readonly ContainerVisual _rootVisual;
        private readonly DrawingVisual _gpuVisual;
        private readonly StrokeCollection _emptyRendererStrokes = new();
        private readonly GpuInkD3D11Engine _engine;

        private StrokeCollection _subscribedStrokes;
        private readonly Dictionary<Stroke, GpuStrokeCacheEntry> _strokeCache = new();
        private readonly HashSet<Stroke> _dirtyStrokes = new();
        private readonly List<Stroke> _pendingAppend = new();
        private readonly HashSet<Stroke> _pendingAppendSet = new();

        private bool _fullRedrawNeeded = true;
        private bool _surfaceResizeNeeded = true;
        private bool _hasDirtyRect;
        private Rect _dirtyDipRect = Rect.Empty;
        private bool _flushScheduled;
        private int _batchDepth;
        private bool _disposed;

        private ImageSource _lastDrawnSource;
        private double _lastDrawnWidth;
        private double _lastDrawnHeight;

        private double _dpiX = 1.0;
        private double _dpiY = 1.0;

        private bool _hasPreviewTransform;
        private Matrix _previewMatrix = Matrix.Identity;
        private bool _visualPreviewActive;
        // Small scenes stay on the vector D3D path so repeated zoom never magnifies a
        // low-resolution cache. Bitmap preview is reserved for genuinely dense scenes.
        private const int VisualPreviewMinimumSegments = 4096;
        private const int VisualPreviewMinimumStrokes = 64;
        // Repeated zoom magnifies this cache by several times. A 1024px cache makes dense
        // pages visibly jump when the exact surface settles; 2048 keeps 1080p content stable.
        private const int WorldPreviewMaxDimension = 2048;
        private const int SelectionBasePreviewMaxDimension = 1024;
        private const int SelectionPreviewMaxDimension = 2048;
        private const int MaxPreviewOverlayPoints = 65_536;
        private BitmapSource _worldPreviewBitmap;
        private Rect _worldPreviewBounds = Rect.Empty;
        private bool _worldPreviewValid;
        private Matrix _worldPreviewBaseMatrix = Matrix.Identity;
        private bool _showingWorldPreview;
        private bool _heldWorldPreview;
        private readonly List<Stroke> _worldPreviewOverlaySources = new();
        private readonly HashSet<Stroke> _worldPreviewOverlaySourceSet =
            new(ReferenceEqualityComparer.Instance);
        private int _worldPreviewOverlayPointCount;
        private BitmapSource _viewportPreviewBitmap;
        private Rect _viewportPreviewBounds = Rect.Empty;
        private Matrix _viewportPreviewBaseMatrix = Matrix.Identity;
        private bool _viewportPreviewValid;
        private bool _showingViewportPreview;
        private bool _previewUsesViewportBitmap;
        private long _visualPreviewDrawCount;
        private long _zoomDiagPreviewSession;
        private long _zoomDiagTransformAttempts;
        private long _zoomDiagSelectionFrames;
        private long _zoomDiagSelectionDraws;
        private long _zoomDiagTransformSessionFrames;
        private long _zoomDiagTransformActiveFrames;
        private bool _zoomDiagTransformSessionActive;
        private bool _lastSettleKeptHeldPreview;
        private string _zoomDiagLastTransformOutcome = string.Empty;

        private BitmapSource _selectionBaseBitmap;
        private Rect _selectionBaseBounds = Rect.Empty;
        private BitmapSource _selectionPreviewBitmap;
        private Rect _selectionPreviewBounds = Rect.Empty;
        private readonly List<Stroke> _selectionPreviewSources = new();
        private readonly HashSet<Stroke> _selectionPreviewSourceSet =
            new(ReferenceEqualityComparer.Instance);
        private bool _selectionPreviewActive;
        private bool _selectionPreviewHeld;
        private bool _selectionPreviewDisplayed;
        private bool _selectionPreviewStartedHeld;
        private bool _selectionPreviewEngineWasCurrent;
        private Matrix _selectionPreviewMatrix = Matrix.Identity;
        private Matrix _selectionTransformBaseline = Matrix.Identity;
        private bool _applyingSelectionTransform;
        private long _sceneVersion = 1;
        private long _sceneBoundsVersion = -1;
        private Rect _sceneBounds = Rect.Empty;
        private DispatcherTimer _idleReleaseTimer;
        private DispatcherTimer _heldPreviewSettleTimer;
        // Keep the cached gesture bitmap visible long enough that a quick follow-up
        // move/zoom/rotate reuses it instead of forcing a full-resolution settle between gestures.
        private static readonly TimeSpan HeldPreviewSettleDelay = TimeSpan.FromMilliseconds(650);
        private static readonly TimeSpan IdleSurfaceReleaseDelay = TimeSpan.FromSeconds(15);

        internal static string LastAttachFailureReason { get; private set; }
        internal string FallbackReason { get; private set; }

        public bool IsActive => !_disposed && _engine != null && _engine.IsHealthy;
        public bool IsHardware => _engine?.IsHardware == true;
        public bool UsingD3DImage => _engine?.UsingD3DImage == true;
        public int CachedStrokeCount => _strokeCache.Count;
        public int BatchDepth => _batchDepth;
        public bool HasPendingWork => _fullRedrawNeeded || _hasDirtyRect || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0 || _surfaceResizeNeeded;
        public bool HasPreviewTransform => _hasPreviewTransform;
        public bool IsSelectionPreviewActive => _selectionPreviewActive;
        public bool IsSelectionPreviewHeld => _selectionPreviewHeld;
        internal Transform VisualTransform => _gpuVisual.Transform;
        internal GpuInkD3D11Engine Engine => _engine;
        internal long VisualPreviewDrawCount => _visualPreviewDrawCount;
        internal bool LastSettleKeptHeldPreview => _lastSettleKeptHeldPreview;

        internal string DescribeZoomPreviewState()
        {
            int pixelWidth = _engine?.PixelWidth ?? 0;
            int pixelHeight = _engine?.PixelHeight ?? 0;
            long sceneBuilds = _engine?.SceneCacheBuildCount ?? -1;
            int sceneSegments = _engine?.SceneSourceSegmentCount ?? -1;
            bool pending = _fullRedrawNeeded || _hasDirtyRect || _surfaceResizeNeeded
                || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0;
            string transform = _gpuVisual.Transform == null
                ? "null"
                : GpuInkZoomDiagnostics.Matrix(_gpuVisual.Transform.Value);
            return
                $"gpu(active={IsActive} hw={IsHardware} d3d={UsingD3DImage} size={pixelWidth}x{pixelHeight} " +
                $"visual={_visualPreviewActive} hasTransform={_hasPreviewTransform} held={_heldWorldPreview} " +
                $"showWorld={_showingWorldPreview} showViewport={_showingViewportPreview} " +
                $"worldValid={_worldPreviewValid} viewportValid={_viewportPreviewValid} " +
                $"draws={_visualPreviewDrawCount} sessions={_zoomDiagPreviewSession} " +
                $"sceneBuilds={sceneBuilds} sceneSourceSegs={sceneSegments} pending={pending} " +
                $"full={_fullRedrawNeeded} dirtyRect={_hasDirtyRect} dirtyStrokes={_dirtyStrokes.Count} " +
                $"pendingAppend={_pendingAppend.Count} batch={_batchDepth} " +
                $"selectionActive={_selectionPreviewActive} selectionHeld={_selectionPreviewHeld} " +
                $"selectionShown={_selectionPreviewDisplayed} visualMatrix={transform})";
        }

        internal string DescribeZoomBuffers()
        {
            return
                $"buffers(world={GpuInkZoomDiagnostics.Bitmap(_worldPreviewBitmap)} " +
                $"worldBounds={GpuInkZoomDiagnostics.Rect(_worldPreviewBounds)} " +
                $"worldBase={GpuInkZoomDiagnostics.Matrix(_worldPreviewBaseMatrix)} " +
                $"overlaySources={_worldPreviewOverlaySources.Count} overlayPoints={_worldPreviewOverlayPointCount} " +
                $"viewport={GpuInkZoomDiagnostics.Bitmap(_viewportPreviewBitmap)} " +
                $"viewportBounds={GpuInkZoomDiagnostics.Rect(_viewportPreviewBounds)} " +
                $"viewportBase={GpuInkZoomDiagnostics.Matrix(_viewportPreviewBaseMatrix)} " +
                $"dpi={GpuInkZoomDiagnostics.Number(_dpiX)}x{GpuInkZoomDiagnostics.Number(_dpiY)} " +
                $"sceneVersion={_sceneVersion})";
        }

        internal string DescribeHudStatus()
        {
            if (IsActive)
                return _engine.DescribeHudStatus(_strokeCache.Count, _hasPreviewTransform);

            return string.IsNullOrWhiteSpace(FallbackReason)
                ? "未启用 · 已回退 WPF"
                : $"故障({FallbackReason}) · 已回退 WPF";
        }

        private GpuInkCanvasHost(
            InkCanvas inkCanvas,
            InkPresenter inkPresenter,
            object renderer,
            PropertyInfo rendererStrokesProp,
            ContainerVisual rootVisual,
            GpuInkD3D11Engine engine)
        {
            _inkCanvas = inkCanvas;
            _inkPresenter = inkPresenter;
            _renderer = renderer;
            _rendererStrokesProp = rendererStrokesProp;
            _rootVisual = rootVisual;
            _engine = engine;

            _gpuVisual = new DrawingVisual();
            _inkPresenter.ClipToBounds = false;
            _rootVisual.Children.Insert(0, _gpuVisual);

            UpdateDpi();

            // Detach WPF's CPU stroke renderer so it creates zero StrokeVisuals.
            _rendererStrokesProp.SetValue(_renderer, _emptyRendererStrokes);

            if (_engine.SharedD3DImage != null)
                _engine.SharedD3DImage.IsFrontBufferAvailableChanged += OnFrontBufferAvailableChanged;

            _inkCanvas.StrokesReplaced += OnStrokesReplaced;
            _inkCanvas.SizeChanged += OnInkCanvasSizeChanged;
            _inkCanvas.IsVisibleChanged += OnInkCanvasIsVisibleChanged;
            SubscribeStrokes(_inkCanvas.Strokes);
            RebuildCache();
            ScheduleFlush();
        }

        public static GpuInkCanvasHost TryAttach(InkCanvas inkCanvas)
        {
            LastAttachFailureReason = null;
            if (inkCanvas == null)
            {
                LastAttachFailureReason = "InkCanvas 为空";
                return null;
            }

            try
            {
                inkCanvas.ApplyTemplate();

                var presenterField = typeof(InkCanvas).GetField("_inkPresenter", NonPublicInstance);
                var presenter = presenterField?.GetValue(inkCanvas) as InkPresenter;
                if (presenter == null)
                {
                    LastAttachFailureReason = "无法获取 InkPresenter";
                    LogHelper.WriteLogToFile("[GpuInk] 无法获取 InkCanvas._inkPresenter，回退 WPF 渲染", LogHelper.LogType.Warning);
                    return null;
                }

                var rendererField = typeof(InkPresenter).GetField("_renderer", NonPublicInstance);
                var renderer = rendererField?.GetValue(presenter);
                if (renderer == null)
                {
                    LastAttachFailureReason = "无法获取 WPF Renderer";
                    LogHelper.WriteLogToFile("[GpuInk] 无法获取 InkPresenter._renderer，回退 WPF 渲染", LogHelper.LogType.Warning);
                    return null;
                }

                var rendererType = renderer.GetType();
                var strokesProp = rendererType.GetProperty("Strokes", AnyInstance);
                var rootVisualField = rendererType.GetField("_rootVisual", NonPublicInstance);
                var rootVisual = rootVisualField?.GetValue(renderer) as ContainerVisual;

                if (strokesProp == null || rootVisual == null || !strokesProp.CanWrite)
                {
                    LastAttachFailureReason = "Renderer 内部成员不匹配";
                    LogHelper.WriteLogToFile("[GpuInk] WPF Renderer 内部成员不匹配，回退 WPF 渲染", LogHelper.LogType.Warning);
                    return null;
                }

                var ensureRoot = typeof(InkPresenter).GetMethod("EnsureRootVisual", NonPublicInstance);
                ensureRoot?.Invoke(presenter, null);

                var engine = GpuInkD3D11Engine.TryCreate();
                if (engine == null)
                {
                    LastAttachFailureReason = GpuInkD3D11Engine.LastCreateFailureReason ?? "D3D11 引擎创建失败";
                    LogHelper.WriteLogToFile("[GpuInk] D3D11 引擎创建失败，回退 WPF 渲染", LogHelper.LogType.Warning);
                    return null;
                }

                return new GpuInkCanvasHost(inkCanvas, presenter, renderer, strokesProp, rootVisual, engine);
            }
            catch (Exception ex)
            {
                LastAttachFailureReason = ex.Message;
                LogHelper.WriteLogToFile($"[GpuInk] 挂载失败，回退 WPF 渲染: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
        }

        public void BeginBatchUpdate()
        {
            if (_disposed) return;
            _batchDepth++;
        }

        public void EndBatchUpdate(bool flushImmediately = false)
        {
            if (_disposed || _batchDepth == 0) return;
            _batchDepth--;
            if (_batchDepth == 0 && HasPendingWork)
            {
                if (_heldWorldPreview || _selectionPreviewActive || _selectionPreviewHeld)
                {
                    if (_heldWorldPreview || _selectionPreviewHeld)
                        ScheduleHeldPreviewSettlement();
                    return;
                }
                if (flushImmediately)
                    FlushNow();
                else
                    ScheduleFlush();
            }
        }

        public void FlushPendingIfNotBatched()
        {
            if (_disposed || _batchDepth != 0 || !HasPendingWork) return;
            if (_heldWorldPreview || _selectionPreviewActive || _selectionPreviewHeld) return;
            FlushNow();
        }

        /// <summary>Pre-builds the gesture-time world bitmap after a page restore.</summary>
        public void WarmPreviewCache()
        {
            if (_disposed || _batchDepth > 0 || _selectionPreviewActive || _selectionPreviewHeld) return;
            if (HasPendingWork) FlushNow();
            if (!CanUseVisualPreview()) return;
            EnsureWorldPreviewBitmap();
        }

        /// <summary>
        /// Builds a persistent two-layer preview for a lasso selection: unselected ink stays in
        /// one bitmap, while the selected ink is composited from a higher-resolution bitmap with
        /// a WPF GPU matrix transform. Interactive move/scale/rotate therefore never rewrites
        /// all <see cref="Stroke.StylusPoints"/> or the 4K D3D presentation target per frame.
        /// </summary>
        public bool BeginSelectionPreview(StrokeCollection selected)
        {
            if (_disposed || !IsActive || selected == null || selected.Count == 0) return false;
            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            long diagDrawsBefore = _zoomDiagSelectionDraws;
            _zoomDiagSelectionFrames = 0;

            void TraceBegin(string outcome, int sourceCount, int previewSourceCount)
            {
                GpuInkZoomDiagnostics.Trace("host-selection-preview-begin",
                    $"outcome={outcome} requestedStrokes={selected.Count} sourceStrokes={sourceCount} " +
                    $"previewSources={previewSourceCount} selectionDraws={diagDrawsBefore}->{_zoomDiagSelectionDraws} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted))} " +
                    $"{DescribeZoomBuffers()} {DescribeZoomPreviewState()}");
            }

            CancelHeldPreviewSettlement();

            if (_selectionPreviewBitmap != null
                && _selectionPreviewSources.Count == selected.Count)
            {
                bool same = true;
                for (int i = 0; i < selected.Count; i++)
                {
                    if (!_selectionPreviewSourceSet.Contains(selected[i]))
                    {
                        same = false;
                        break;
                    }
                }
                if (same)
                {
                    _selectionTransformBaseline = _selectionPreviewMatrix;
                    _selectionPreviewStartedHeld = _selectionPreviewHeld;
                    _selectionPreviewActive = true;
                    _selectionPreviewHeld = false;
                    _selectionPreviewDisplayed = false;
                    _flushScheduled = false;
                    DrawSelectionPreview();
                    TraceBegin("reused", _selectionPreviewSources.Count, _selectionPreviewSourceSet.Count);
                    return true;
                }
            }

            if (!CreateSelectionPreviewBitmaps(selected)) return false;
            int diagSourceCount = _selectionPreviewSources.Count;
            int diagPreviewSourceCount = _selectionPreviewSourceSet.Count;
            _selectionTransformBaseline = Matrix.Identity;
            _selectionPreviewStartedHeld = false;
            _selectionPreviewMatrix = Matrix.Identity;
            _selectionPreviewActive = true;
            _selectionPreviewHeld = false;
            _flushScheduled = false;
            DrawSelectionPreview();
            TraceBegin("created", diagSourceCount, diagPreviewSourceCount);
            return true;
        }

        /// <summary>
        /// Aborts the current gesture's preview updates. A preview that was already held
        /// before the gesture stays visible; a newly allocated one falls back to the engine.
        /// </summary>
        public void CancelSelectionPreviewGesture()
        {
            if (_disposed || !_selectionPreviewActive) return;
            GpuInkZoomDiagnostics.Trace("host-selection-gesture-cancel",
                $"frames={_zoomDiagSelectionFrames} " +
                $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                DescribeZoomPreviewState());
            _selectionPreviewActive = false;
            if (_selectionPreviewStartedHeld && _selectionPreviewDisplayed
                && _selectionPreviewBitmap != null)
            {
                _selectionPreviewHeld = true;
                _selectionPreviewMatrix = _selectionTransformBaseline;
                DrawSelectionPreview();
                return;
            }
            if (_selectionPreviewEngineWasCurrent)
            {
                CancelSelectionPreview(restoreEngineVisual: true);
            }
            else
            {
                CancelSelectionPreview(restoreEngineVisual: false);
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
        }

        /// <summary>
        /// Applies a transform relative to the state at <see cref="BeginSelectionPreview"/>.
        /// The transform is composed after any transform already baked into the preview.
        /// </summary>
        public void UpdateSelectionPreview(Matrix deltaFromGestureStart)
        {
            if (_disposed || (!_selectionPreviewActive && !_selectionPreviewHeld)
                || !_selectionPreviewDisplayed || _selectionPreviewBitmap == null)
                return;
            long started = GpuInkZoomDiagnostics.StartTiming();
            long frame = ++_zoomDiagSelectionFrames;
            _selectionPreviewMatrix = Matrix.Multiply(_selectionTransformBaseline, deltaFromGestureStart);
            DrawSelectionPreview();
            bool finite = IsFiniteMatrix(_selectionPreviewMatrix) && _selectionPreviewMatrix.HasInverse;
            if (!finite)
            {
                GpuInkZoomDiagnostics.WarningThrottled("selection-preview-invalid-matrix",
                    "host-selection-invalid-matrix",
                    $"frame={frame} delta={GpuInkZoomDiagnostics.Matrix(deltaFromGestureStart)} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                    DescribeZoomPreviewState(),
                    150);
            }
            if (!finite || GpuInkZoomDiagnostics.ShouldTraceSample(frame, 6, 8))
            {
                GpuInkZoomDiagnostics.Trace("host-selection-transform",
                    $"frame={frame} delta={GpuInkZoomDiagnostics.Matrix(deltaFromGestureStart)} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                    $"selectionDraws={_zoomDiagSelectionDraws} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"{DescribeZoomBuffers()} {DescribeZoomPreviewState()}");
            }
        }

        /// <summary>
        /// Applies the accumulated model change once while keeping the already-correct preview
        /// visible. The GPU surface catches up lazily only when a later edit actually needs it.
        /// </summary>
        public bool CommitSelectionPreview(Action applyModelChange)
        {
            if (_disposed || (!_selectionPreviewActive && !_selectionPreviewHeld))
                return false;
            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            long diagFrames = _zoomDiagSelectionFrames;
            long diagDrawsBefore = _zoomDiagSelectionDraws;
            var diagMatrix = _selectionPreviewMatrix;
            _applyingSelectionTransform = true;
            _selectionPreviewActive = false;
            _selectionPreviewHeld = true;
            _fullRedrawNeeded = true;
            _flushScheduled = false;
            try
            {
                applyModelChange?.Invoke();
            }
            finally
            {
                _applyingSelectionTransform = false;
            }
            if (_selectionPreviewDisplayed) DrawSelectionPreview();
            ScheduleHeldPreviewSettlement();
            GpuInkZoomDiagnostics.Trace("host-selection-commit",
                $"frames={diagFrames} selectionDraws={diagDrawsBefore}->{_zoomDiagSelectionDraws} " +
                $"matrix={GpuInkZoomDiagnostics.Matrix(diagMatrix)} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted))} " +
                DescribeZoomPreviewState());
            return true;
        }

        public void CancelSelectionPreview(bool restoreEngineVisual = true)
        {
            if (_disposed || (!_selectionPreviewActive && !_selectionPreviewHeld
                && !_selectionPreviewDisplayed))
                return;
            GpuInkZoomDiagnostics.Trace("host-selection-cancel",
                $"restoreEngine={restoreEngineVisual} frames={_zoomDiagSelectionFrames} " +
                $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                DescribeZoomPreviewState());
            ClearSelectionPreviewData();
            if (restoreEngineVisual)
                RestoreEngineVisual();
            else
                ClearGpuVisual();
        }

        private void ClearSelectionPreviewData()
        {
            _selectionPreviewActive = false;
            _selectionPreviewHeld = false;
            _selectionPreviewDisplayed = false;
            _selectionBaseBitmap = null;
            _selectionPreviewBitmap = null;
            _selectionBaseBounds = Rect.Empty;
            _selectionPreviewBounds = Rect.Empty;
            _selectionPreviewSources.Clear();
            _selectionPreviewSourceSet.Clear();
            _selectionPreviewMatrix = Matrix.Identity;
            _selectionTransformBaseline = Matrix.Identity;
            _selectionPreviewStartedHeld = false;
            _selectionPreviewEngineWasCurrent = false;
        }

        private void BeginZoomDiagTransformSession()
        {
            _zoomDiagPreviewSession++;
            _zoomDiagTransformSessionFrames = 0;
            _zoomDiagTransformActiveFrames = 0;
            _zoomDiagTransformSessionActive = true;
            _zoomDiagLastTransformOutcome = string.Empty;
        }

        private void TraceZoomDiagTransform(string outcome, Matrix matrix, long started,
            string detail, bool beginSession)
        {
            double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(started);
            bool startedSession = beginSession || !_zoomDiagTransformSessionActive;
            if (startedSession) BeginZoomDiagTransformSession();
            _zoomDiagTransformSessionFrames++;
            if (outcome == "visual-transform" || outcome == "selection-layered-transform")
                _zoomDiagTransformActiveFrames++;
            bool outcomeChanged = !string.Equals(_zoomDiagLastTransformOutcome, outcome, StringComparison.Ordinal);
            bool sampled = GpuInkZoomDiagnostics.ShouldTraceSample(
                _zoomDiagTransformSessionFrames, firstSamples: 4, every: 8);
            if (startedSession || outcomeChanged || sampled)
            {
                string extra = startedSession || outcomeChanged
                    ? $" {DescribeZoomBuffers()}"
                    : string.Empty;
                GpuInkZoomDiagnostics.Trace("host-preview-transform",
                    $"session={_zoomDiagPreviewSession} frame={_zoomDiagTransformSessionFrames} " +
                    $"attempt={_zoomDiagTransformAttempts} outcome={outcome} " +
                    $"detail={detail ?? "none"} {GpuInkZoomDiagnostics.Matrix(matrix)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)}" +
                    $"{extra} {DescribeZoomPreviewState()}");
            }
            if (elapsed >= 24)
            {
                GpuInkZoomDiagnostics.WarningThrottled("host-preview-frame-slow",
                    "host-preview-frame-slow",
                    $"session={_zoomDiagPreviewSession} frame={_zoomDiagTransformSessionFrames} " +
                    $"outcome={outcome} ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} " +
                    $"{GpuInkZoomDiagnostics.Matrix(matrix)} {DescribeZoomPreviewState()}",
                    250);
            }
            _zoomDiagLastTransformOutcome = outcome;
        }

        private void EndZoomDiagTransformSession(string reason)
        {
            if (!_zoomDiagTransformSessionActive) return;
            GpuInkZoomDiagnostics.Trace("host-preview-session-end",
                $"session={_zoomDiagPreviewSession} reason={reason} " +
                $"frames={_zoomDiagTransformSessionFrames} activeFrames={_zoomDiagTransformActiveFrames} " +
                $"{DescribeZoomPreviewState()}");
            _zoomDiagTransformSessionActive = false;
            _zoomDiagTransformSessionFrames = 0;
            _zoomDiagTransformActiveFrames = 0;
            _zoomDiagLastTransformOutcome = string.Empty;
        }

        public void SetPreviewTransform(Matrix dipTransform)
        {
            if (_disposed) return;
            long attempt = ++_zoomDiagTransformAttempts;
            long started = GpuInkZoomDiagnostics.StartTiming();
            if (!double.IsFinite(dipTransform.M11) || !double.IsFinite(dipTransform.M12)
                || !double.IsFinite(dipTransform.M21) || !double.IsFinite(dipTransform.M22)
                || !double.IsFinite(dipTransform.OffsetX) || !double.IsFinite(dipTransform.OffsetY)
                || !dipTransform.HasInverse)
            {
                GpuInkZoomDiagnostics.WarningThrottled("host-preview-invalid",
                    "host-preview-invalid",
                    $"attempt={attempt} finite={IsFiniteMatrix(dipTransform)} " +
                    $"invertible={dipTransform.HasInverse} {GpuInkZoomDiagnostics.Matrix(dipTransform)} " +
                    $"{DescribeZoomPreviewState()}",
                    250);
                return;
            }

            // A selection gesture owns its own selected-layer transform. A board roam must
            // finish (or cancel) first instead of silently transforming both layers together.
            if (_selectionPreviewActive && !_selectionPreviewHeld)
            {
                GpuInkZoomDiagnostics.TraceThrottled("host-preview-selection-block",
                    "host-preview-selection-block",
                    $"attempt={attempt} {GpuInkZoomDiagnostics.Matrix(dipTransform)} " +
                    $"{DescribeZoomPreviewState()}",
                    250);
                return;
            }
            if (!_selectionPreviewActive && !_selectionPreviewHeld)
                ClearSelectionPreviewData();

            if (dipTransform.IsIdentity)
            {
                GpuInkZoomDiagnostics.Trace("host-preview-identity",
                    $"attempt={attempt} {DescribeZoomPreviewState()}");
                ClearPreviewTransform();
                return;
            }

            // Dense pages can contain hundreds of thousands of tiny segments. Re-rasterizing
            // them for every pan/zoom/rotate frame makes a 40-100 ms frame even on D3D11.
            // Pick exactly one cached bitmap for the whole gesture. Mixing a viewport snapshot
            // with the whole-scene cache creates a moving crisp/blurry seam as soon as the ink
            // reaches the screen edge or moves off-screen, which reads as flicker and residue.
            bool hasPreviewSource = (_worldPreviewValid && _worldPreviewBitmap != null)
                || (_viewportPreviewValid && _viewportPreviewBitmap != null);
            bool continueHeld = _heldWorldPreview && hasPreviewSource
                && (_showingWorldPreview || _showingViewportPreview);
            bool continueSelection = _selectionPreviewHeld && _selectionPreviewDisplayed;
            bool wantsVisualPreview = _visualPreviewActive || continueHeld || continueSelection
                || (!_hasPreviewTransform && CanUseVisualPreview());
            if (wantsVisualPreview)
            {
                bool previewSourceReady = true;
                if (!_visualPreviewActive && !continueHeld && !continueSelection)
                {
                    bool viewportCovers = CanViewportPreviewCoverViewport(dipTransform);
                    previewSourceReady = viewportCovers
                        ? EnsureViewportPreviewBitmap()
                        : EnsureWorldPreviewBitmap() || EnsureViewportPreviewBitmap();
                }
                if (!previewSourceReady)
                {
                    // Fall through to the exact GPU transform path when preview allocation fails.
                }
                else
                {
                    bool startedSession = !_zoomDiagTransformSessionActive;
                    if (startedSession) BeginZoomDiagTransformSession();
                    _visualPreviewActive = true;
                    CancelHeldPreviewSettlement();
                    _hasPreviewTransform = true;
                    _previewMatrix = dipTransform;
                    if (_selectionPreviewDisplayed)
                    {
                        SetVisualTransform(Matrix.Multiply(_worldPreviewBaseMatrix, dipTransform));
                    }
                    else
                    {
                        if (!_showingWorldPreview && !_showingViewportPreview)
                        {
                            DrawVisualPreviewBitmap(
                                chooseSource: true,
                                allowViewport: true,
                                outerTransform: dipTransform);
                        }
                        else if (_previewUsesViewportBitmap
                                 && !CanViewportPreviewCoverViewport(dipTransform))
                        {
                            // A gesture that started as pure zoom can later gain a pan/rotation.
                            // Swap to the single world bitmap before it exposes a transparent edge.
                            DrawVisualPreviewBitmap(
                                chooseSource: true,
                                allowViewport: false,
                                outerTransform: dipTransform,
                                intentionalRedraw: true);
                        }
                        SetVisualTransform(dipTransform);
                    }
                    TraceZoomDiagTransform(
                        _selectionPreviewDisplayed ? "selection-layered-transform" : "visual-transform",
                        dipTransform, started,
                        $"selection={_selectionPreviewDisplayed} continueHeld={continueHeld} " +
                        $"continueSelection={continueSelection}",
                        beginSession: false);
                    return;
                }
            }

            bool startedExactSession = !_zoomDiagTransformSessionActive;
            bool belowBitmapThreshold = !ShouldUseBitmapPreview();
            string fallbackReason = wantsVisualPreview
                ? "preview-allocation-failed"
                : belowBitmapThreshold
                    ? "below-bitmap-threshold"
                    : "visual-preview-not-ready";
            if (startedExactSession)
            {
                string details =
                    $"attempt={attempt} reason={fallbackReason} " +
                    $"{GpuInkZoomDiagnostics.Matrix(dipTransform)} " +
                    $"{DescribeZoomBuffers()} {DescribeZoomPreviewState()}";
                if (belowBitmapThreshold)
                    GpuInkZoomDiagnostics.Trace("host-preview-exact-selected", details);
                else
                    GpuInkZoomDiagnostics.Warning("host-preview-exact-fallback", details);
            }
            _hasPreviewTransform = true;
            _previewMatrix = dipTransform;
            _fullRedrawNeeded = true;
            if (_batchDepth == 0)
                ScheduleFlush();
            TraceZoomDiagTransform("exact-gpu-transform", dipTransform, started,
                $"reason={fallbackReason} scheduled={_batchDepth == 0}",
                beginSession: startedExactSession);
        }

        public void ClearPreviewTransform(bool flushIfNeeded = false)
        {
            if (_disposed) return;
            if (!_hasPreviewTransform) return;
            long started = GpuInkZoomDiagnostics.StartTiming();
            bool wasVisualPreview = _visualPreviewActive;
            var previewMatrix = _previewMatrix;
            GpuInkZoomDiagnostics.Trace("host-preview-clear-begin",
                $"flushIfNeeded={flushIfNeeded} visual={wasVisualPreview} " +
                $"{GpuInkZoomDiagnostics.Matrix(previewMatrix)} {DescribeZoomPreviewState()}");
            _visualPreviewActive = false;
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;

            void TraceClearEnd(string outcome, string extra = null)
            {
                EndZoomDiagTransformSession(outcome);
                GpuInkZoomDiagnostics.Trace("host-preview-clear",
                    $"outcome={outcome} visual={wasVisualPreview} " +
                    $"{GpuInkZoomDiagnostics.Matrix(previewMatrix)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"{(string.IsNullOrEmpty(extra) ? string.Empty : extra + " ")}" +
                    DescribeZoomPreviewState());
            }

            if (wasVisualPreview)
            {
                bool committed = _dirtyStrokes.Count > 0 || _fullRedrawNeeded || _pendingAppend.Count > 0;
                if (_selectionPreviewHeld && _selectionPreviewDisplayed)
                {
                    if (committed)
                    {
                        _worldPreviewBaseMatrix = Matrix.Multiply(_worldPreviewBaseMatrix, previewMatrix);
                        if (_viewportPreviewValid)
                            _viewportPreviewBaseMatrix =
                                Matrix.Multiply(_viewportPreviewBaseMatrix, previewMatrix);
                        _fullRedrawNeeded = true;
                        SetVisualTransform(_worldPreviewBaseMatrix);
                    }
                    else if (!_worldPreviewBaseMatrix.IsIdentity)
                    {
                        SetVisualTransform(_worldPreviewBaseMatrix);
                    }
                    else
                    {
                        _gpuVisual.Transform = null;
                    }
                    TraceClearEnd("selection-held",
                        $"committed={committed} worldBase={GpuInkZoomDiagnostics.Matrix(_worldPreviewBaseMatrix)}");
                    return;
                }
                if (committed)
                {
                    _worldPreviewBaseMatrix = Matrix.Multiply(_worldPreviewBaseMatrix, previewMatrix);
                    if (_viewportPreviewValid)
                        _viewportPreviewBaseMatrix =
                            Matrix.Multiply(_viewportPreviewBaseMatrix, previewMatrix);
                }
                bool previewShowing = _showingWorldPreview || _showingViewportPreview;
                bool previewAvailable = (_worldPreviewValid && _worldPreviewBitmap != null)
                    || (_viewportPreviewValid && _viewportPreviewBitmap != null);
                if (previewAvailable && previewShowing && (committed || _heldWorldPreview))
                {
                    _heldWorldPreview = true;
                    if (committed) _fullRedrawNeeded = true;
                    DrawVisualPreviewBitmap();
                    SetVisualTransform(null);
                    ScheduleHeldPreviewSettlement();
                    TraceClearEnd("held-preview",
                        $"committed={committed} worldBase={GpuInkZoomDiagnostics.Matrix(_worldPreviewBaseMatrix)} " +
                        $"viewportBase={GpuInkZoomDiagnostics.Matrix(_viewportPreviewBaseMatrix)}");
                    return;
                }
                _heldWorldPreview = false;
                RestoreEngineVisual();
                if (_batchDepth == 0 && HasPendingWork)
                {
                    if (flushIfNeeded)
                        FlushNow();
                    else
                        ScheduleFlush();
                }
                TraceClearEnd("restored-engine", $"committed={committed}");
                return;
            }
            _fullRedrawNeeded = true;
            if (_batchDepth == 0)
            {
                if (flushIfNeeded)
                    FlushNow();
                else
                    ScheduleFlush();
            }
            TraceClearEnd("exact-scheduled",
                $"worldBase={GpuInkZoomDiagnostics.Matrix(_worldPreviewBaseMatrix)} " +
                $"viewportBase={GpuInkZoomDiagnostics.Matrix(_viewportPreviewBaseMatrix)}");
        }

        private static bool IsFiniteMatrix(Matrix matrix)
        {
            return double.IsFinite(matrix.M11) && double.IsFinite(matrix.M12)
                && double.IsFinite(matrix.M21) && double.IsFinite(matrix.M22)
                && double.IsFinite(matrix.OffsetX) && double.IsFinite(matrix.OffsetY);
        }

        public void NotifyDpiChanged()
        {
            if (_disposed) return;
            double oldX = _dpiX, oldY = _dpiY;
            UpdateDpi();
            if (oldX != _dpiX || oldY != _dpiY)
            {
                CancelSelectionPreview(restoreEngineVisual: false);
                ClearSelectionPreviewData();
                CancelVisualPreview(restoreEngineVisual: false);
                InvalidateWorldPreview();
                InvalidateViewportPreview();
                _surfaceResizeNeeded = true;
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
        }

        /// <summary>
        /// Releases the GPU scene buffer, presentation surface and managed stroke cache immediately
        /// when an explicit clear/delete already removed every stroke. Reopening/inking recreates
        /// them lazily on the next flush.
        /// </summary>
        public void ReleaseEmptySurfaceNow()
        {
            if (_disposed || _inkCanvas.Strokes?.Count > 0) return;
            _idleReleaseTimer?.Stop();
            CancelSelectionPreview(restoreEngineVisual: false);
            ClearSelectionPreviewData();
            CancelVisualPreview(restoreEngineVisual: false);
            InvalidateWorldPreview();
            InvalidateViewportPreview();
            _fullRedrawNeeded = false;
            _hasDirtyRect = false;
            _dirtyDipRect = Rect.Empty;
            _dirtyStrokes.Clear();
            foreach (var stroke in _strokeCache.Keys)
                stroke.Invalidated -= OnStrokeInvalidated;
            _strokeCache.Clear();
            ClearPendingAppend();
            ClearGpuVisual();
            _engine.ReleaseIdleSurfaces();
            _surfaceResizeNeeded = true;
            _fullRedrawNeeded = true;
        }

        public void FlushNow() => FlushNow(settleHeldPreview: true);

        /// <summary>
        /// Replaces a held gesture preview with the exact GPU surface before a new input mode
        /// starts. The warm preview cache is retained for later gestures.
        /// </summary>
        public void SettleHeldPreviewNow()
        {
            if (_disposed || _visualPreviewActive || _selectionPreviewActive) return;
            CancelHeldPreviewSettlement();
            if (_heldWorldPreview || _selectionPreviewHeld)
            {
                GpuInkZoomDiagnostics.Trace("host-settle-now",
                    $"heldWorld={_heldWorldPreview} selectionHeld={_selectionPreviewHeld} " +
                    DescribeZoomPreviewState());
                FlushNow();
            }
        }

        private void FlushNow(bool settleHeldPreview)
        {
            if (_disposed) return;
            bool settlingDiag = !_visualPreviewActive && settleHeldPreview
                && (_heldWorldPreview || _selectionPreviewHeld);
            bool heldPreviewVisibleForSwap = settlingDiag
                && ((_selectionPreviewHeld && _selectionPreviewDisplayed)
                    || (_heldWorldPreview
                        && (_showingWorldPreview || _showingViewportPreview)));
            long diagStarted = settlingDiag ? GpuInkZoomDiagnostics.StartTiming() : 0;
            long diagBuildsBefore = _engine?.SceneCacheBuildCount ?? -1;
            if (settlingDiag)
            {
                _lastSettleKeptHeldPreview = false;
                GpuInkZoomDiagnostics.Trace("host-settle-begin",
                    $"settleHeldPreview={settleHeldPreview} heldWorld={_heldWorldPreview} " +
                    $"selectionHeld={_selectionPreviewHeld} " +
                    $"{DescribeZoomBuffers()} {DescribeZoomPreviewState()}");
            }

            void TraceSettleAbort(string reason)
            {
                if (!settlingDiag) return;
                if (heldPreviewVisibleForSwap)
                {
                    _showingWorldPreview = false;
                    _showingViewportPreview = false;
                    _selectionPreviewDisplayed = false;
                    _previewUsesViewportBitmap = false;
                    _gpuVisual.Transform = null;
                    ClearGpuVisual();
                }
                GpuInkZoomDiagnostics.Trace("host-settle-abort",
                    $"reason={reason} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted))} " +
                    DescribeZoomPreviewState());
            }

            bool refreshViewportPreview = false;
            if (settlingDiag)
            {
                CancelHeldPreviewSettlement();
                if (_selectionPreviewHeld)
                {
                    _selectionPreviewActive = false;
                    _selectionPreviewHeld = false;
                    _selectionPreviewEngineWasCurrent = true;
                    refreshViewportPreview = true;
                }
                if (_heldWorldPreview)
                {
                    _heldWorldPreview = false;
                    refreshViewportPreview = true;
                    // Keep the held preview on screen while the exact surface is rebuilt.
                    // Clearing it first exposes a blank/stale D3DImage for hundreds of ms.
                }
                _hasPreviewTransform = false;
                _previewMatrix = Matrix.Identity;
                _fullRedrawNeeded = true;
            }
            if (_selectionPreviewActive
                || (_visualPreviewActive
                    && (_showingWorldPreview || _showingViewportPreview || _selectionPreviewDisplayed))
                || (!settleHeldPreview && (_heldWorldPreview || _selectionPreviewHeld
                    || _showingWorldPreview || _showingViewportPreview || _selectionPreviewDisplayed)))
            {
                _flushScheduled = false;
                TraceSettleAbort("preview-still-active");
                return;
            }
            _flushScheduled = false;
            bool enginePreviewActive = _hasPreviewTransform && !_visualPreviewActive;

            if (!_engine.IsHealthy)
            {
                TraceSettleAbort("engine-unhealthy");
                DetachRendererFallback();
                return;
            }

            UpdateDpi();
            var strokes = _inkCanvas.Strokes;
            if ((strokes == null || strokes.Count == 0) && _engine.PixelWidth == 0)
            {
                _fullRedrawNeeded = false;
                _hasDirtyRect = false;
                _dirtyDipRect = Rect.Empty;
                ClearPendingAppend();
                _surfaceResizeNeeded = true;
                InvalidateViewportPreview();
                TraceSettleAbort("empty-surface");
                return;
            }

            if (strokes == null || strokes.Count == 0)
            {
                ScheduleIdleSurfaceRelease();
            }
            else
            {
                CancelIdleSurfaceRelease();
            }

            double dipW = _inkCanvas.ActualWidth > 0 ? _inkCanvas.ActualWidth :
                !double.IsNaN(_inkCanvas.Width) && _inkCanvas.Width > 0 ? _inkCanvas.Width : 1920;
            double dipH = _inkCanvas.ActualHeight > 0 ? _inkCanvas.ActualHeight :
                !double.IsNaN(_inkCanvas.Height) && _inkCanvas.Height > 0 ? _inkCanvas.Height : 1080;
            int pxW = Math.Max(1, (int)Math.Ceiling(dipW * _dpiX));
            int pxH = Math.Max(1, (int)Math.Ceiling(dipH * _dpiY));

            if (_surfaceResizeNeeded || _engine.PixelWidth != pxW || _engine.PixelHeight != pxH)
            {
                if (!_engine.EnsureSurfaceSize(pxW, pxH))
                {
                    TraceSettleAbort("ensure-surface-failed");
                    DetachRendererFallback();
                    return;
                }
                _surfaceResizeNeeded = false;
                _fullRedrawNeeded = true;
            }

            if (_dirtyStrokes.Count > 0)
            {
                if (_dirtyStrokes.Count >= 64)
                {
                    var dirtyList = new List<Stroke>(_dirtyStrokes.Count);
                    foreach (var s in _dirtyStrokes)
                    {
                        if (_strokeCache.ContainsKey(s))
                            dirtyList.Add(s);
                    }
                    var rebuiltArr = new GpuStrokeCacheEntry[dirtyList.Count];
                    Parallel.For(0, dirtyList.Count, i => rebuiltArr[i] = GpuStrokeCacheEntry.Build(dirtyList[i]));
                    for (int i = 0; i < dirtyList.Count; i++)
                    {
                        var stroke = dirtyList[i];
                        if (_pendingAppendSet.Contains(stroke))
                        {
                            _strokeCache[stroke] = rebuiltArr[i];
                        }
                        else
                        {
                            UnionDirtyDip(_strokeCache[stroke].DipBounds);
                            _strokeCache[stroke] = rebuiltArr[i];
                            UnionDirtyDip(rebuiltArr[i].DipBounds);
                        }
                    }
                }
                else
                {
                    foreach (var stroke in _dirtyStrokes)
                    {
                        if (!_strokeCache.TryGetValue(stroke, out var oldEntry)) continue;
                        var rebuilt = GpuStrokeCacheEntry.Build(stroke);
                        if (_pendingAppendSet.Contains(stroke))
                        {
                            _strokeCache[stroke] = rebuilt;
                        }
                        else
                        {
                            UnionDirtyDip(oldEntry.DipBounds);
                            _strokeCache[stroke] = rebuilt;
                            UnionDirtyDip(rebuilt.DipBounds);
                        }
                    }
                }
                _dirtyStrokes.Clear();
            }

            if (enginePreviewActive && (_hasDirtyRect || _pendingAppend.Count > 0))
                _fullRedrawNeeded = true;

            bool didFullRedraw = false;
            bool renderedFrame = false;
            if (_fullRedrawNeeded)
            {
                var items = BuildOrderedItemList(strokes);
                _fullRedrawNeeded = false;
                _hasDirtyRect = false;
                _dirtyDipRect = Rect.Empty;
                ClearPendingAppend();
                if (enginePreviewActive)
                {
                    var m = _previewMatrix;
                    var vt1 = new System.Numerics.Vector4(
                        (float)(m.M11 * _dpiX),
                        (float)(m.M22 * _dpiY),
                        (float)(m.OffsetX * _dpiX),
                        (float)(m.OffsetY * _dpiY));
                    var vt2 = new System.Numerics.Vector4(
                        (float)(m.M21 * _dpiX),
                        (float)(m.M12 * _dpiY),
                        0f,
                        0f);
                    _engine.RenderFull(items, vt1, vt2, _sceneVersion, isPreview: true);
                }
                else
                {
                    _engine.RenderFull(items, new System.Numerics.Vector4((float)_dpiX, (float)_dpiY, 0f, 0f), System.Numerics.Vector4.Zero, _sceneVersion);
                }
                didFullRedraw = true;
                renderedFrame = true;
            }
            else if (_hasDirtyRect)
            {
                RawRect dirtyPx = DipRectToPixelRect(_dirtyDipRect, pxW, pxH);
                long dirtyArea = (long)Math.Max(0, dirtyPx.Right - dirtyPx.Left) * Math.Max(0, dirtyPx.Bottom - dirtyPx.Top);
                long fullArea = (long)pxW * pxH;
                var items = BuildOrderedItemList(strokes);
                _hasDirtyRect = false;
                _dirtyDipRect = Rect.Empty;
                ClearPendingAppend();

                if (dirtyArea > fullArea * 6 / 10)
                {
                    _engine.RenderFull(items, (float)_dpiX, (float)_dpiY);
                    didFullRedraw = true;
                    renderedFrame = true;
                }
                else if (dirtyArea > 0)
                {
                    _engine.RenderDirtyRect(items, dirtyPx, (float)_dpiX, (float)_dpiY);
                    renderedFrame = true;
                }
            }
            else if (_pendingAppend.Count > 0)
            {
                var appendItems = new List<(Stroke, GpuStrokeCacheEntry)>(_pendingAppend.Count);
                for (int i = 0; i < _pendingAppend.Count; i++)
                {
                    var s = _pendingAppend[i];
                    if (_strokeCache.TryGetValue(s, out var e))
                        appendItems.Add((s, e));
                }
                ClearPendingAppend();
                _engine.RenderIncrementalAppend(appendItems, (float)_dpiX, (float)_dpiY);
                renderedFrame = true;
            }

            if (_engine.ConsumeNeedsFullRedraw() && _engine.IsHealthy)
            {
                var recoveryItems = BuildOrderedItemList(strokes);
                _engine.RenderFull(recoveryItems, new System.Numerics.Vector4((float)_dpiX, (float)_dpiY, 0f, 0f), System.Numerics.Vector4.Zero, _sceneVersion);
                didFullRedraw = true;
                renderedFrame = true;
            }

            if (!_engine.IsHealthy)
            {
                TraceSettleAbort("renderer-became-unhealthy");
                DetachRendererFallback();
                return;
            }

            if (renderedFrame)
                HudDiagnosticsRuntime.NotifyCanvasActivity();

            UpdateVisualDrawing(pxW / _dpiX, pxH / _dpiY, forceRedraw: didFullRedraw);
            if (settlingDiag)
            {
                _lastSettleKeptHeldPreview = heldPreviewVisibleForSwap;
                // The exact surface is now complete and synchronized. Swap in one UI mutation.
                _showingWorldPreview = false;
                _showingViewportPreview = false;
                _selectionPreviewDisplayed = false;
                _previewUsesViewportBitmap = false;
                _gpuVisual.Transform = null;
                if (_worldPreviewValid)
                {
                    // The accumulated world bitmap belongs to an older zoom generation.
                    // Rebuild it lazily from the current model only if a later gesture needs it.
                    InvalidateWorldPreview();
                }
            }
            if (refreshViewportPreview)
            {
                InvalidateViewportPreview();
                if (CanUseVisualPreview()) EnsureViewportPreviewBitmap();
            }
            if (settlingDiag)
            {
                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                long buildsDelta = (_engine.SceneCacheBuildCount - diagBuildsBefore);
                GpuInkZoomDiagnostics.Trace("host-settle-end",
                    $"didFullRedraw={didFullRedraw} renderedFrame={renderedFrame} " +
                    $"refreshViewport={refreshViewportPreview} buildsDelta={buildsDelta} " +
                    $"keptPreviewUntilSwap={heldPreviewVisibleForSwap} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} " +
                    $"{DescribeZoomBuffers()} {DescribeZoomPreviewState()}");
                if (elapsed >= 40)
                {
                    GpuInkZoomDiagnostics.Warning("host-settle-slow",
                        $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} buildsDelta={buildsDelta} " +
                        $"didFullRedraw={didFullRedraw} refreshViewport={refreshViewportPreview} " +
                        DescribeZoomPreviewState());
                }
            }
        }

        public BitmapSource RenderPreviewBitmap(
            double previewWidth,
            double previewHeight,
            double scale,
            double translationX,
            double translationY)
        {
            if (!IsActive) return null;
            int pxW = Math.Max(1, (int)Math.Ceiling(previewWidth));
            int pxH = Math.Max(1, (int)Math.Ceiling(previewHeight));
            var items = BuildOrderedItemList(_inkCanvas.Strokes);
            return _engine.RenderToBitmap(items, pxW, pxH, (float)scale, (float)scale, (float)translationX, (float)translationY);
        }

        internal byte[] ReadBackPixels()
        {
            return IsActive ? _engine.ReadBackL2Pixels() : null;
        }

        internal byte[] RenderPreviewSnapshotPixels(double dipWidth, double dipHeight)
        {
            int pixelWidth = Math.Max(1, (int)Math.Ceiling(dipWidth * _dpiX));
            int pixelHeight = Math.Max(1, (int)Math.Ceiling(dipHeight * _dpiY));
            if (pixelWidth <= 0 || pixelHeight <= 0) return null;
            var visual = new DrawingVisual();
            using (DrawingContext dc = visual.RenderOpen())
            {
                var transform = _gpuVisual.Transform;
                if (transform != null) dc.PushTransform(transform);
                if (_gpuVisual.Drawing != null) dc.DrawDrawing(_gpuVisual.Drawing);
                if (transform != null) dc.Pop();
            }
            var bitmap = new RenderTargetBitmap(
                pixelWidth, pixelHeight, 96 * _dpiX, 96 * _dpiY, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            int stride = pixelWidth * 4;
            var pixels = new byte[stride * pixelHeight];
            bitmap.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        private List<(Stroke Stroke, GpuStrokeCacheEntry Entry)> BuildOrderedItemList(StrokeCollection strokes)
        {
            if (strokes == null || strokes.Count == 0)
                return new List<(Stroke, GpuStrokeCacheEntry)>(0);

            int count = strokes.Count;
            var missing = new List<Stroke>();
            for (int i = 0; i < count; i++)
            {
                var s = strokes[i];
                if (!_strokeCache.ContainsKey(s))
                    missing.Add(s);
            }

            if (missing.Count >= 64)
            {
                var built = new GpuStrokeCacheEntry[missing.Count];
                Parallel.For(0, missing.Count, i => built[i] = GpuStrokeCacheEntry.Build(missing[i]));
                for (int i = 0; i < missing.Count; i++)
                {
                    _strokeCache[missing[i]] = built[i];
                    missing[i].Invalidated += OnStrokeInvalidated;
                }
            }
            else
            {
                for (int i = 0; i < missing.Count; i++)
                {
                    _strokeCache[missing[i]] = GpuStrokeCacheEntry.Build(missing[i]);
                    missing[i].Invalidated += OnStrokeInvalidated;
                }
            }

            var items = new List<(Stroke, GpuStrokeCacheEntry)>(count);
            for (int i = 0; i < count; i++)
            {
                var s = strokes[i];
                items.Add((s, _strokeCache[s]));
            }
            return items;
        }

        private void RebuildCache()
        {
            ClearSelectionPreviewData();
            foreach (var stroke in _strokeCache.Keys)
                stroke.Invalidated -= OnStrokeInvalidated;
            _strokeCache.Clear();
            _dirtyStrokes.Clear();
            ClearPendingAppend();
            InvalidateWorldPreview();
            InvalidateViewportPreview();
            _sceneVersion++;
            _sceneBoundsVersion = -1;

            var strokes = _inkCanvas.Strokes;
            if (strokes != null && strokes.Count > 0)
            {
                int count = strokes.Count;
                var arr = new Stroke[count];
                strokes.CopyTo(arr, 0);
                var entries = new GpuStrokeCacheEntry[count];
                if (count >= 64)
                    Parallel.For(0, count, i => entries[i] = GpuStrokeCacheEntry.Build(arr[i]));
                else
                    for (int i = 0; i < count; i++) entries[i] = GpuStrokeCacheEntry.Build(arr[i]);

                for (int i = 0; i < count; i++)
                {
                    _strokeCache[arr[i]] = entries[i];
                    arr[i].Invalidated += OnStrokeInvalidated;
                }
            }
            _fullRedrawNeeded = true;
        }

        private void SubscribeStrokes(StrokeCollection strokes)
        {
            if (ReferenceEquals(_subscribedStrokes, strokes)) return;
            if (_subscribedStrokes != null)
                _subscribedStrokes.StrokesChanged -= OnStrokesChanged;
            _subscribedStrokes = strokes;
            if (_subscribedStrokes != null)
                _subscribedStrokes.StrokesChanged += OnStrokesChanged;
        }

        private void OnStrokesReplaced(object sender, InkCanvasStrokesReplacedEventArgs e)
        {
            if (_disposed) return;
            CancelSelectionPreview(restoreEngineVisual: false);
            ClearSelectionPreviewData();
            CancelVisualPreview(restoreEngineVisual: false);
            try { _rendererStrokesProp.SetValue(_renderer, _emptyRendererStrokes); } catch { }
            SubscribeStrokes(e.NewStrokes);
            RebuildCache();
            _sceneVersion++;
            ScheduleFlush();
        }

        private void OnStrokesChanged(object sender, StrokeCollectionChangedEventArgs e)
        {
            if (_disposed) return;

            int removedCount = e.Removed?.Count ?? 0;
            int addedCount = e.Added?.Count ?? 0;
            bool viewportWasShowing = _showingViewportPreview;
            if (removedCount > 0 || addedCount > 0)
                InvalidateViewportPreview();
            bool extendWorldPreview = addedCount > 0 && removedCount == 0
                && TryExtendWorldPreview(e.Added);
            if (removedCount > 0 || addedCount > 0)
            {
                if (!extendWorldPreview)
                {
                    bool hidStaleEngine = _visualPreviewActive || _heldWorldPreview
                        || _showingWorldPreview || _showingViewportPreview
                        || _selectionPreviewActive || _selectionPreviewHeld || _selectionPreviewDisplayed;
                    if (_selectionPreviewActive || _selectionPreviewHeld || _selectionPreviewDisplayed)
                        CancelSelectionPreview(restoreEngineVisual: false);
                    ClearSelectionPreviewData();
                    CancelVisualPreview(restoreEngineVisual: false);
                    InvalidateWorldPreview();
                    if (hidStaleEngine) _fullRedrawNeeded = true;
                }
                else if (viewportWasShowing && !_selectionPreviewDisplayed
                         && !_showingWorldPreview)
                {
                    _heldWorldPreview = true;
                    DrawWorldPreviewBitmap();
                    SetVisualTransform(_worldPreviewBaseMatrix);
                }
                _sceneVersion++;
                _sceneBoundsVersion = -1;
            }
            bool removedRenderedStroke = false;
            bool syncAppendEligible = false;

            if (removedCount > 0)
            {
                for (int i = 0; i < removedCount; i++)
                {
                    var s = e.Removed[i];
                    s.Invalidated -= OnStrokeInvalidated;
                    _dirtyStrokes.Remove(s);
                    bool wasPending = _pendingAppendSet.Remove(s);
                    if (wasPending)
                        _pendingAppend.Remove(s);
                    if (_strokeCache.Remove(s, out var oldEntry) && !wasPending)
                    {
                        UnionDirtyDip(oldEntry.DipBounds);
                        removedRenderedStroke = true;
                    }
                }

                if (removedRenderedStroke)
                    ClearPendingAppend();

                if (_inkCanvas.Strokes.Count == 0)
                {
                    _fullRedrawNeeded = true;
                    ScheduleIdleSurfaceRelease();
                }
            }

            if (addedCount > 0)
            {
                CancelIdleSurfaceRelease();
                bool canCheckTailAppend = removedCount == 0 && !_fullRedrawNeeded && !_hasDirtyRect && _dirtyStrokes.Count == 0;
                int total = _inkCanvas.Strokes.Count;
                bool isTailAppend = canCheckTailAppend && addedCount <= total;

                if (addedCount >= 64)
                {
                    var arr = new Stroke[addedCount];
                    e.Added.CopyTo(arr, 0);
                    var built = new GpuStrokeCacheEntry[addedCount];
                    Parallel.For(0, addedCount, i => built[i] = GpuStrokeCacheEntry.Build(arr[i]));
                    for (int i = 0; i < addedCount; i++)
                    {
                        var s = arr[i];
                        var entry = built[i];
                        _strokeCache[s] = entry;
                        s.Invalidated += OnStrokeInvalidated;
                        if (isTailAppend && !ReferenceEquals(_inkCanvas.Strokes[total - addedCount + i], s))
                            isTailAppend = false;
                        if (!isTailAppend)
                            UnionDirtyDip(entry.DipBounds);
                    }
                    if (isTailAppend)
                    {
                        for (int i = 0; i < arr.Length; i++)
                            AddPendingAppend(arr[i]);
                    }
                }
                else
                {
                    for (int i = 0; i < addedCount; i++)
                    {
                        var s = e.Added[i];
                        var entry = GpuStrokeCacheEntry.Build(s);
                        _strokeCache[s] = entry;
                        s.Invalidated += OnStrokeInvalidated;
                        if (isTailAppend && !ReferenceEquals(_inkCanvas.Strokes[total - addedCount + i], s))
                            isTailAppend = false;
                        if (isTailAppend)
                            AddPendingAppend(s);
                        else
                            UnionDirtyDip(entry.DipBounds);
                    }
                }

                if (!isTailAppend)
                    ClearPendingAppend();
                else if (addedCount <= 4)
                    syncAppendEligible = true;
            }

            bool previewDisplayed = (_heldWorldPreview
                    && (_showingWorldPreview || _showingViewportPreview))
                || (_selectionPreviewHeld && _selectionPreviewDisplayed);
            if (previewDisplayed && !_visualPreviewActive
                && addedCount > 0 && removedCount == 0)
                return;

            if (_batchDepth == 0 && addedCount > 0 && _engine.PixelWidth == 0)
            {
                FlushNow();
            }
            else if (_batchDepth == 0 && removedCount == 0 && syncAppendEligible
                && !_surfaceResizeNeeded && !_fullRedrawNeeded && !_hasDirtyRect
                && _dirtyStrokes.Count == 0 && _engine.PixelWidth > 0 && _engine.PixelHeight > 0)
            {
                FlushNow();
            }
            else
            {
                ScheduleFlush();
            }
        }

        private void OnStrokeInvalidated(object sender, EventArgs e)
        {
            if (_disposed || sender is not Stroke stroke) return;
            if (!_strokeCache.TryGetValue(stroke, out var entry)) return;
            entry.IsDirty = true;
            _dirtyStrokes.Add(stroke);

            if (_applyingSelectionTransform || _visualPreviewActive)
            {
                _sceneVersion++;
                _sceneBoundsVersion = -1;
                if (!_pendingAppendSet.Contains(stroke))
                    ClearPendingAppend();
                _fullRedrawNeeded = true;
                _flushScheduled = false;
                return;
            }
            InvalidateViewportPreview();

            bool overlaySource = _worldPreviewOverlaySourceSet.Contains(stroke);
            bool overlayPreviewAvailable =
                (_worldPreviewValid && _worldPreviewBitmap != null)
                || (_selectionPreviewDisplayed && _selectionPreviewBitmap != null);
            if (!(overlaySource && overlayPreviewAvailable))
            {
                if (_selectionPreviewActive || _selectionPreviewHeld || _selectionPreviewDisplayed)
                {
                    CancelSelectionPreview(restoreEngineVisual: false);
                    _fullRedrawNeeded = true;
                }
                ClearSelectionPreviewData();
                if (_heldWorldPreview) CancelVisualPreview(restoreEngineVisual: false);
                if (_worldPreviewValid) InvalidateWorldPreview();
            }
            else
            {
                if (_selectionPreviewDisplayed)
                    DrawSelectionPreview();
                else if (_showingWorldPreview)
                    DrawWorldPreviewBitmap();
            }
            _sceneVersion++;
            _sceneBoundsVersion = -1;
            if (!_pendingAppendSet.Contains(stroke))
                ClearPendingAppend();
            bool heldPreviewVisible = _selectionPreviewHeld
                || (_heldWorldPreview && (_showingWorldPreview || _showingViewportPreview));
            if (heldPreviewVisible)
            {
                _fullRedrawNeeded = true;
                _flushScheduled = false;
                return;
            }
            ScheduleFlush();
        }

        private bool CanUseVisualPreview()
        {
            if (_engine == null || !_engine.IsHealthy || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                || !ShouldUseBitmapPreview()
                || _fullRedrawNeeded || _hasDirtyRect || _surfaceResizeNeeded
                || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0
                || _inkCanvas.Strokes == null || _inkCanvas.Strokes.Count == 0)
                return false;
            return !GetCachedSceneBounds().IsEmpty;
        }

        private bool ShouldUseBitmapPreview()
        {
            if (_engine == null || !_engine.IsHealthy || _inkCanvas == null || _inkCanvas.Strokes == null)
                return false;
            return _engine.SceneSourceSegmentCount >= VisualPreviewMinimumSegments
                || _inkCanvas.Strokes.Count >= VisualPreviewMinimumStrokes;
        }

        private bool TryExtendWorldPreview(StrokeCollection added)
        {
            if (added == null || added.Count == 0
                || (!(_worldPreviewValid && _worldPreviewBitmap != null)
                    && !(_selectionPreviewDisplayed && _selectionPreviewBitmap != null))
                || _visualPreviewActive || _surfaceResizeNeeded
                || ((!_heldWorldPreview && !_selectionPreviewHeld)
                    && (_fullRedrawNeeded || _hasDirtyRect))
                || (!_heldWorldPreview && !_selectionPreviewHeld && _dirtyStrokes.Count > 0))
                return false;
            for (int i = 0; i < added.Count; i++)
                if (added[i] == null || added[i].GetType() != typeof(Stroke)) return false;

            int addedPoints = 0;
            foreach (Stroke stroke in added) addedPoints += stroke.StylusPoints.Count;
            if (_worldPreviewOverlayPointCount + addedPoints > MaxPreviewOverlayPoints) return false;
            foreach (Stroke stroke in added)
            {
                if (_worldPreviewOverlaySourceSet.Add(stroke))
                {
                    _worldPreviewOverlaySources.Add(stroke);
                    _worldPreviewOverlayPointCount += stroke.StylusPoints.Count;
                }
            }

            if (_selectionPreviewDisplayed)
            {
                DrawSelectionPreview();
            }
            else if (_showingWorldPreview)
            {
                _heldWorldPreview = true;
                DrawWorldPreviewBitmap();
            }
            return true;
        }

        private bool CreateSelectionPreviewBitmaps(StrokeCollection selected)
        {
            if (_engine == null || !_engine.IsHealthy || selected == null || selected.Count == 0)
                return false;

            _selectionPreviewEngineWasCurrent = !_fullRedrawNeeded && !_hasDirtyRect
                && _dirtyStrokes.Count == 0 && _pendingAppend.Count == 0;
            RefreshStrokeCacheForPreview();
            var selectedSet = new HashSet<Stroke>(ReferenceEqualityComparer.Instance);
            foreach (Stroke stroke in selected)
                if (stroke != null) selectedSet.Add(stroke);
            if (selectedSet.Count == 0) return false;

            var allItems = BuildOrderedItemList(_inkCanvas.Strokes);
            var baseItems = new List<(Stroke, GpuStrokeCacheEntry)>(allItems.Count);
            var selectedItems = new List<(Stroke, GpuStrokeCacheEntry)>(selectedSet.Count);
            Rect baseBounds = Rect.Empty;
            Rect selectedBounds = Rect.Empty;
            for (int i = 0; i < allItems.Count; i++)
            {
                var item = allItems[i];
                if (selectedSet.Contains(item.Item1))
                {
                    selectedItems.Add(item);
                    UnionBounds(ref selectedBounds, item.Item2?.DipBounds ?? Rect.Empty);
                }
                else
                {
                    baseItems.Add(item);
                    UnionBounds(ref baseBounds, item.Item2?.DipBounds ?? Rect.Empty);
                }
            }
            if (selectedItems.Count == 0 || selectedBounds.IsEmpty) return false;
            if (!baseBounds.IsEmpty) baseBounds.Inflate(2, 2);
            selectedBounds.Inflate(2, 2);

            _engine.InvalidateSceneCache();
            BitmapSource baseBitmap = null;
            if (baseItems.Count > 0 && !baseBounds.IsEmpty)
            {
                baseBitmap = _engine.RenderScenePreviewToBitmap(
                    baseItems, baseBounds, SelectionBasePreviewMaxDimension, _sceneVersion,
                    (float)Math.Max(_dpiX, _dpiY));
                _engine.InvalidateSceneCache();
                if (baseBitmap == null) return false;
            }
            BitmapSource selectedBitmap = _engine.RenderScenePreviewToBitmap(
                selectedItems, selectedBounds, SelectionPreviewMaxDimension, _sceneVersion,
                (float)Math.Max(_dpiX, _dpiY));
            _engine.InvalidateSceneCache();
            if (selectedBitmap == null)
            {
                baseBitmap = null;
                return false;
            }

            _visualPreviewActive = false;
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;
            _heldWorldPreview = false;
            _showingWorldPreview = false;
            _showingViewportPreview = false;
            _worldPreviewValid = false;
            _worldPreviewBitmap = null;
            _worldPreviewBounds = Rect.Empty;
            _worldPreviewBaseMatrix = Matrix.Identity;
            _worldPreviewOverlaySources.Clear();
            _worldPreviewOverlaySourceSet.Clear();
            _worldPreviewOverlayPointCount = 0;

            _selectionBaseBitmap = baseBitmap;
            _selectionBaseBounds = baseBitmap == null ? Rect.Empty : baseBounds;
            _selectionPreviewBitmap = selectedBitmap;
            _selectionPreviewBounds = selectedBounds;
            _selectionPreviewSources.Clear();
            _selectionPreviewSourceSet.Clear();
            foreach (Stroke stroke in selected)
            {
                if (stroke == null || !_selectionPreviewSourceSet.Add(stroke)) continue;
                _selectionPreviewSources.Add(stroke);
            }
            _selectionPreviewMatrix = Matrix.Identity;
            _selectionTransformBaseline = Matrix.Identity;
            _selectionPreviewDisplayed = false;
            _gpuVisual.Transform = null;
            _fullRedrawNeeded = true;
            return true;
        }

        private void RefreshStrokeCacheForPreview()
        {
            if (_dirtyStrokes.Count > 0)
            {
                var dirty = new List<Stroke>(_dirtyStrokes.Count);
                foreach (var stroke in _dirtyStrokes)
                    if (_strokeCache.ContainsKey(stroke)) dirty.Add(stroke);
                var rebuilt = new GpuStrokeCacheEntry[dirty.Count];
                if (dirty.Count >= 64)
                    Parallel.For(0, dirty.Count, i => rebuilt[i] = GpuStrokeCacheEntry.Build(dirty[i]));
                else
                    for (int i = 0; i < dirty.Count; i++) rebuilt[i] = GpuStrokeCacheEntry.Build(dirty[i]);
                for (int i = 0; i < dirty.Count; i++) _strokeCache[dirty[i]] = rebuilt[i];
                _dirtyStrokes.Clear();
            }
            ClearPendingAppend();
            _hasDirtyRect = false;
            _dirtyDipRect = Rect.Empty;
        }

        private static void UnionBounds(ref Rect bounds, Rect add)
        {
            if (add.IsEmpty || add.Width <= 0 || add.Height <= 0) return;
            bounds = bounds.IsEmpty ? add : Rect.Union(bounds, add);
        }

        private void DrawSelectionPreview()
        {
            if (_selectionBaseBitmap == null && _selectionPreviewBitmap == null) return;
            long started = GpuInkZoomDiagnostics.StartTiming();
            using (DrawingContext dc = _gpuVisual.RenderOpen())
            {
                if (_selectionBaseBitmap != null)
                    dc.DrawImage(_selectionBaseBitmap, _selectionBaseBounds);
                if (_selectionPreviewBitmap != null)
                {
                    dc.PushTransform(new MatrixTransform(_selectionPreviewMatrix));
                    dc.DrawImage(_selectionPreviewBitmap, _selectionPreviewBounds);
                    dc.Pop();
                }
                DrawPreviewOverlaySources(dc);
            }
            _zoomDiagSelectionDraws++;
            _lastDrawnSource = null;
            _lastDrawnWidth = 0;
            _lastDrawnHeight = 0;
            _showingWorldPreview = false;
            _showingViewportPreview = false;
            _selectionPreviewDisplayed = true;
            if (GpuInkZoomDiagnostics.ShouldTraceSample(_zoomDiagSelectionDraws, 4, 12))
            {
                GpuInkZoomDiagnostics.Trace("host-selection-draw",
                    $"draw={_zoomDiagSelectionDraws} frame={_zoomDiagSelectionFrames} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                    $"baseBitmap={GpuInkZoomDiagnostics.Bitmap(_selectionBaseBitmap)} " +
                    $"baseBounds={GpuInkZoomDiagnostics.Rect(_selectionBaseBounds)} " +
                    $"selectedBitmap={GpuInkZoomDiagnostics.Bitmap(_selectionPreviewBitmap)} " +
                    $"selectedBounds={GpuInkZoomDiagnostics.Rect(_selectionPreviewBounds)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    DescribeZoomPreviewState());
            }
        }

        private void DrawPreviewOverlaySources(DrawingContext dc)
        {
            if (_worldPreviewOverlaySources.Count == 0) return;
            var inverse = _worldPreviewBaseMatrix;
            if (!inverse.HasInverse) return;
            inverse.Invert();
            dc.PushTransform(new MatrixTransform(inverse));
            foreach (var stroke in _worldPreviewOverlaySources)
            {
                if (stroke == null || !_inkCanvas.Strokes.Contains(stroke)) continue;
                stroke.Draw(dc);
            }
            dc.Pop();
        }

        private Rect GetCachedSceneBounds()
        {
            if (_sceneBoundsVersion == _sceneVersion) return _sceneBounds;
            var bounds = Rect.Empty;
            foreach (var entry in _strokeCache.Values)
            {
                if (entry == null || entry.IsEmpty) continue;
                bounds.Union(entry.DipBounds);
            }
            _sceneBounds = bounds;
            _sceneBoundsVersion = _sceneVersion;
            return bounds;
        }

        private bool EnsureWorldPreviewBitmap()
        {
            if (_worldPreviewValid && _worldPreviewBitmap != null) return true;
            if (!CanUseVisualPreview())
            {
                GpuInkZoomDiagnostics.WarningThrottled("world-preview-not-ready",
                    "host-world-preview-unavailable",
                    DescribeZoomBuffers() + " " + DescribeZoomPreviewState(),
                    250);
                return false;
            }
            long started = GpuInkZoomDiagnostics.StartTiming();
            long buildsBefore = _engine.SceneCacheBuildCount;
            Rect bounds = GetCachedSceneBounds();
            // 留一点抗锯齿边距，避免平移/旋转到边缘时裁到半透明像素。
            bounds.Inflate(2, 2);
            var items = BuildOrderedItemList(_inkCanvas.Strokes);
            GpuInkZoomDiagnostics.Trace("host-world-preview-begin",
                $"items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(bounds)} " +
                $"maxDimension={WorldPreviewMaxDimension} sceneVersion={_sceneVersion} " +
                DescribeZoomPreviewState());
            var bitmap = _engine.RenderScenePreviewToBitmap(
                items, bounds, WorldPreviewMaxDimension, _sceneVersion,
                (float)Math.Max(_dpiX, _dpiY));
            long buildsDelta = _engine.SceneCacheBuildCount - buildsBefore;
            if (bitmap == null)
            {
                GpuInkZoomDiagnostics.Warning("host-world-preview-failed",
                    $"items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(bounds)} " +
                    $"buildsDelta={buildsDelta} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    DescribeZoomPreviewState());
                return false;
            }
            _worldPreviewBitmap = bitmap;
            _worldPreviewBounds = bounds;
            _worldPreviewBaseMatrix = Matrix.Identity;
            _worldPreviewValid = true;
            _worldPreviewOverlaySources.Clear();
            _worldPreviewOverlaySourceSet.Clear();
            _worldPreviewOverlayPointCount = 0;
            GpuInkZoomDiagnostics.Trace("host-world-preview-ready",
                $"items={items.Count} bitmap={GpuInkZoomDiagnostics.Bitmap(bitmap)} " +
                $"bounds={GpuInkZoomDiagnostics.Rect(bounds)} buildsDelta={buildsDelta} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                DescribeZoomBuffers());
            return true;
        }

        private bool EnsureViewportPreviewBitmap()
        {
            if (_viewportPreviewValid && _viewportPreviewBitmap != null) return true;
            if (!CanUseVisualPreview()
                || _engine == null || !_engine.IsHealthy || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                || _fullRedrawNeeded || _hasDirtyRect || _surfaceResizeNeeded
                || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0)
            {
                GpuInkZoomDiagnostics.WarningThrottled("viewport-preview-not-ready",
                    "host-viewport-preview-unavailable",
                    $"engineHealthy={_engine?.IsHealthy} " +
                    $"enginePixels={_engine?.PixelWidth}x{_engine?.PixelHeight} " +
                    $"full={_fullRedrawNeeded} dirtyRect={_hasDirtyRect} resize={_surfaceResizeNeeded} " +
                    $"dirtyStrokes={_dirtyStrokes.Count} pendingAppend={_pendingAppend.Count} " +
                    DescribeZoomPreviewState(),
                    250);
                return false;
            }
            long started = GpuInkZoomDiagnostics.StartTiming();
            var bitmap = _engine.CaptureOutputBitmap();
            if (bitmap == null)
            {
                GpuInkZoomDiagnostics.Warning("host-viewport-capture-failed",
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    DescribeZoomPreviewState());
                return false;
            }
            _viewportPreviewBitmap = bitmap;
            _viewportPreviewBounds = new Rect(
                0, 0, bitmap.PixelWidth / _dpiX, bitmap.PixelHeight / _dpiY);
            _viewportPreviewBaseMatrix = Matrix.Identity;
            _viewportPreviewValid = true;
            GpuInkZoomDiagnostics.Trace("host-viewport-preview-ready",
                $"bitmap={GpuInkZoomDiagnostics.Bitmap(bitmap)} " +
                $"bounds={GpuInkZoomDiagnostics.Rect(_viewportPreviewBounds)} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                DescribeZoomBuffers());
            return true;
        }

        private void InvalidateWorldPreview()
        {
            bool relevant = _worldPreviewValid || _worldPreviewBitmap != null
                || _heldWorldPreview || (_visualPreviewActive && _showingWorldPreview);
            if (relevant)
            {
                string details = DescribeZoomBuffers() + " " + DescribeZoomPreviewState();
                GpuInkZoomDiagnostics.Trace("host-world-preview-invalidate", details);
                if (_visualPreviewActive && _showingWorldPreview)
                {
                    GpuInkZoomDiagnostics.WarningThrottled("world-invalidated-during-preview",
                        "host-layer-invalidated-during-preview",
                        "layer=world " + details,
                        250);
                }
            }
            _worldPreviewBitmap = null;
            _worldPreviewBounds = Rect.Empty;
            _worldPreviewBaseMatrix = Matrix.Identity;
            _worldPreviewValid = false;
            _heldWorldPreview = false;
            _worldPreviewOverlaySources.Clear();
            _worldPreviewOverlaySourceSet.Clear();
            _worldPreviewOverlayPointCount = 0;
        }

        private void InvalidateViewportPreview()
        {
            bool relevant = _viewportPreviewValid || _viewportPreviewBitmap != null
                || (_visualPreviewActive && _showingViewportPreview);
            if (relevant)
            {
                string details = DescribeZoomBuffers() + " " + DescribeZoomPreviewState();
                GpuInkZoomDiagnostics.Trace("host-viewport-preview-invalidate", details);
                if (_visualPreviewActive && _showingViewportPreview)
                {
                    GpuInkZoomDiagnostics.WarningThrottled("viewport-invalidated-during-preview",
                        "host-layer-invalidated-during-preview",
                        "layer=viewport " + details,
                        250);
                }
            }
            _viewportPreviewBitmap = null;
            _viewportPreviewBounds = Rect.Empty;
            _viewportPreviewBaseMatrix = Matrix.Identity;
            _viewportPreviewValid = false;
            _showingViewportPreview = false;
        }

        private bool CanViewportPreviewCoverViewport(Matrix outerTransform)
        {
            if (!_viewportPreviewValid || _viewportPreviewBitmap == null
                || _viewportPreviewBounds.IsEmpty)
                return false;
            var snapshotToScreen = Matrix.Multiply(_viewportPreviewBaseMatrix, outerTransform);
            if (!IsFiniteMatrix(snapshotToScreen) || !snapshotToScreen.HasInverse)
                return false;
            var screenToSnapshot = snapshotToScreen;
            screenToSnapshot.Invert();

            double left = _viewportPreviewBounds.Left - 0.75;
            double top = _viewportPreviewBounds.Top - 0.75;
            double right = _viewportPreviewBounds.Right + 0.75;
            double bottom = _viewportPreviewBounds.Bottom + 0.75;
            double width = _viewportPreviewBounds.Width;
            double height = _viewportPreviewBounds.Height;
            return IsScreenPointCoveredBySnapshot(screenToSnapshot, 0, 0, left, top, right, bottom)
                && IsScreenPointCoveredBySnapshot(screenToSnapshot, width, 0, left, top, right, bottom)
                && IsScreenPointCoveredBySnapshot(screenToSnapshot, width, height, left, top, right, bottom)
                && IsScreenPointCoveredBySnapshot(screenToSnapshot, 0, height, left, top, right, bottom);
        }

        private static bool IsScreenPointCoveredBySnapshot(
            Matrix screenToSnapshot, double x, double y,
            double left, double top, double right, double bottom)
        {
            Point sourcePoint = screenToSnapshot.Transform(new Point(x, y));
            return sourcePoint.X >= left && sourcePoint.X <= right
                && sourcePoint.Y >= top && sourcePoint.Y <= bottom;
        }

        private void DrawVisualPreviewBitmap(
            bool chooseSource = false,
            bool allowViewport = false,
            Matrix? outerTransform = null,
            bool intentionalRedraw = false)
        {
            bool hasWorld = _worldPreviewValid && _worldPreviewBitmap != null;
            bool hasViewport = _viewportPreviewValid && _viewportPreviewBitmap != null;
            if (!hasWorld && !hasViewport)
            {
                GpuInkZoomDiagnostics.Warning("host-preview-draw-empty",
                    $"visual={_visualPreviewActive} held={_heldWorldPreview} " +
                    DescribeZoomBuffers() + " " + DescribeZoomPreviewState());
                return;
            }
            if (chooseSource)
            {
                _previewUsesViewportBitmap = allowViewport && hasViewport
                    && CanViewportPreviewCoverViewport(outerTransform ?? Matrix.Identity);
            }
            if (_previewUsesViewportBitmap && !hasViewport)
                _previewUsesViewportBitmap = false;
            bool drawViewport = hasViewport && _previewUsesViewportBitmap;
            bool drawWorld = hasWorld && !drawViewport;
            if (!drawViewport && !drawWorld)
            {
                if (hasViewport)
                {
                    drawViewport = true;
                    _previewUsesViewportBitmap = true;
                }
                else
                {
                    drawWorld = true;
                    _previewUsesViewportBitmap = false;
                }
            }
            bool unexpectedRedraw = _visualPreviewActive
                && _zoomDiagTransformActiveFrames > 0 && !intentionalRedraw;
            using (DrawingContext dc = _gpuVisual.RenderOpen())
            {
                if (drawWorld)
                {
                    var world = new DrawingGroup
                    {
                        Transform = new MatrixTransform(_worldPreviewBaseMatrix)
                    };
                    using (var worldDc = world.Open())
                    {
                        worldDc.DrawImage(_worldPreviewBitmap, _worldPreviewBounds);
                        DrawPreviewOverlaySources(worldDc);
                    }
                    if (world.CanFreeze) world.Freeze();
                    dc.DrawDrawing(world);
                }
                if (drawViewport)
                {
                    var viewport = new DrawingGroup
                    {
                        Transform = new MatrixTransform(_viewportPreviewBaseMatrix)
                    };
                    using (var viewportDc = viewport.Open())
                        viewportDc.DrawImage(_viewportPreviewBitmap, _viewportPreviewBounds);
                    if (viewport.CanFreeze) viewport.Freeze();
                    dc.DrawDrawing(viewport);
                }
            }
            _visualPreviewDrawCount++;
            _lastDrawnSource = null;
            _lastDrawnWidth = 0;
            _lastDrawnHeight = 0;
            _showingWorldPreview = drawWorld;
            _showingViewportPreview = drawViewport;
            string details =
                $"draw={_visualPreviewDrawCount} session={_zoomDiagPreviewSession} " +
                $"sessionFrame={_zoomDiagTransformSessionFrames} activeFrames={_zoomDiagTransformActiveFrames} " +
                $"unexpectedRedraw={unexpectedRedraw} source={(_previewUsesViewportBitmap ? "viewport" : "world")} " +
                $"hasWorld={hasWorld} hasViewport={hasViewport} drawWorld={drawWorld} drawViewport={drawViewport} " +
                $"{DescribeZoomBuffers()} {DescribeZoomPreviewState()}";
            GpuInkZoomDiagnostics.Trace("host-preview-draw", details);
            if (unexpectedRedraw)
            {
                GpuInkZoomDiagnostics.WarningThrottled("preview-redraw-active-gesture",
                    "host-preview-redraw-active-gesture",
                    details,
                    150);
            }
        }

        private void DrawWorldPreviewBitmap()
        {
            DrawVisualPreviewBitmap();
        }

        private void RestoreEngineVisual()
        {
            string before = DescribeZoomBuffers() + " " + DescribeZoomPreviewState();
            _showingWorldPreview = false;
            _showingViewportPreview = false;
            _heldWorldPreview = false;
            _previewUsesViewportBitmap = false;
            _gpuVisual.Transform = null;
            if (_engine.PixelWidth > 0 && _engine.PixelHeight > 0
                && _engine.OutputImageSource != null)
            {
                UpdateVisualDrawing(_engine.PixelWidth / _dpiX, _engine.PixelHeight / _dpiY, forceRedraw: true);
            }
            else
            {
                ClearGpuVisual();
            }
            EndZoomDiagTransformSession("restore-engine-visual");
            GpuInkZoomDiagnostics.Trace("host-restore-engine-visual",
                $"output={_engine.OutputImageSource?.GetType().Name ?? "null"} " +
                $"before[{before}] after[{DescribeZoomPreviewState()}]");
        }

        private void SetVisualTransform(Matrix? matrix)
        {
            if (matrix.HasValue)
            {
                var transform = new MatrixTransform(matrix.Value);
                if (transform.CanFreeze) transform.Freeze();
                _gpuVisual.Transform = transform;
            }
            else
            {
                _gpuVisual.Transform = null;
            }
        }

        private void CancelVisualPreview(bool restoreEngineVisual = true)
        {
            if (!_visualPreviewActive && !_heldWorldPreview
                && !_showingWorldPreview && !_showingViewportPreview) return;
            GpuInkZoomDiagnostics.Trace("host-preview-cancel",
                $"restoreEngine={restoreEngineVisual} " +
                DescribeZoomBuffers() + " " + DescribeZoomPreviewState());
            _visualPreviewActive = false;
            _heldWorldPreview = false;
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;
            _showingWorldPreview = false;
            _showingViewportPreview = false;
            _previewUsesViewportBitmap = false;
            if (restoreEngineVisual)
                RestoreEngineVisual();
            else
            {
                ClearGpuVisual();
                EndZoomDiagTransformSession("cancel-without-restore");
                GpuInkZoomDiagnostics.Trace("host-preview-cancel-end",
                    DescribeZoomPreviewState());
            }
        }

        private void AddPendingAppend(Stroke stroke)
        {
            if (_pendingAppendSet.Add(stroke))
                _pendingAppend.Add(stroke);
        }

        private void ClearPendingAppend()
        {
            _pendingAppend.Clear();
            _pendingAppendSet.Clear();
        }

        private void OnInkCanvasSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_disposed) return;
            InvalidateViewportPreview();
            _surfaceResizeNeeded = true;
            _fullRedrawNeeded = true;
            ScheduleFlush();
        }

        private void OnInkCanvasIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_disposed || e.NewValue is not true) return;
            if (_inkCanvas.Strokes?.Count > 0)
            {
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
            else if (_engine.PixelWidth > 0 && _engine.PixelHeight > 0)
            {
                UpdateVisualDrawing(_engine.PixelWidth / _dpiX, _engine.PixelHeight / _dpiY, forceRedraw: true);
            }
        }

        private void OnFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_disposed) return;
            if (e.NewValue is true)
            {
                _engine.RebindD3DImageBackBuffer();
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
            else
            {
                _engine.FallbackToWriteableBitmap();
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
        }

        private void UnionDirtyDip(Rect rect)
        {
            if (rect.IsEmpty) return;
            if (!_hasDirtyRect || _dirtyDipRect.IsEmpty)
            {
                _dirtyDipRect = rect;
                _hasDirtyRect = true;
            }
            else
            {
                _dirtyDipRect.Union(rect);
            }
        }

        private RawRect DipRectToPixelRect(Rect dip, int maxW, int maxH)
        {
            if (dip.IsEmpty) return default;
            int left = Math.Clamp((int)Math.Floor(dip.Left * _dpiX) - 4, 0, maxW);
            int top = Math.Clamp((int)Math.Floor(dip.Top * _dpiY) - 4, 0, maxH);
            int right = Math.Clamp((int)Math.Ceiling(dip.Right * _dpiX) + 4, 0, maxW);
            int bottom = Math.Clamp((int)Math.Ceiling(dip.Bottom * _dpiY) + 4, 0, maxH);
            return new RawRect(left, top, right, bottom);
        }

        private void UpdateDpi()
        {
            try
            {
                var dpi = VisualTreeHelper.GetDpi(_inkCanvas);
                if (dpi.DpiScaleX > 0 && dpi.DpiScaleY > 0)
                {
                    _dpiX = dpi.DpiScaleX;
                    _dpiY = dpi.DpiScaleY;
                }
            }
            catch
            {
                _dpiX = 1.0;
                _dpiY = 1.0;
            }
        }

        private void UpdateVisualDrawing(double dipWidth, double dipHeight, bool forceRedraw = false)
        {
            ImageSource src = _engine.OutputImageSource;
            if (src == null) return;
            if (!forceRedraw &&
                ReferenceEquals(src, _lastDrawnSource) &&
                Math.Abs(dipWidth - _lastDrawnWidth) < 0.01 &&
                Math.Abs(dipHeight - _lastDrawnHeight) < 0.01)
                return;

            if (_visualPreviewActive && (_showingWorldPreview || _showingViewportPreview
                || _selectionPreviewDisplayed))
            {
                GpuInkZoomDiagnostics.WarningThrottled("engine-visual-overwrites-preview",
                    "host-engine-visual-overwrites-preview",
                    $"forceRedraw={forceRedraw} " +
                    $"size={GpuInkZoomDiagnostics.Number(dipWidth, "F1")}x" +
                    $"{GpuInkZoomDiagnostics.Number(dipHeight, "F1")} " +
                    $"source={src.GetType().Name} " +
                    DescribeZoomBuffers() + " " + DescribeZoomPreviewState(),
                    150);
            }
            using (DrawingContext dc = _gpuVisual.RenderOpen())
            {
                dc.DrawImage(src, new Rect(0, 0, dipWidth, dipHeight));
            }
            _lastDrawnSource = src;
            _lastDrawnWidth = dipWidth;
            _lastDrawnHeight = dipHeight;
        }

        private void ScheduleIdleSurfaceRelease()
        {
            if (_disposed || _engine.PixelWidth == 0) return;
            if (_idleReleaseTimer == null)
            {
                _idleReleaseTimer = new DispatcherTimer(DispatcherPriority.Background, _inkCanvas.Dispatcher)
                {
                    Interval = IdleSurfaceReleaseDelay
                };
                _idleReleaseTimer.Tick += OnIdleReleaseTimerTick;
            }
            _idleReleaseTimer.Stop();
            _idleReleaseTimer.Start();
        }

        private void CancelIdleSurfaceRelease()
        {
            _idleReleaseTimer?.Stop();
        }

        private void ScheduleHeldPreviewSettlement()
        {
            if (_disposed || _batchDepth > 0) return;
            if (_heldPreviewSettleTimer == null)
            {
                _heldPreviewSettleTimer = new DispatcherTimer(
                    DispatcherPriority.Background, _inkCanvas.Dispatcher)
                {
                    Interval = HeldPreviewSettleDelay
                };
                _heldPreviewSettleTimer.Tick += OnHeldPreviewSettleTimerTick;
            }
            _heldPreviewSettleTimer.Stop();
            _heldPreviewSettleTimer.Start();
            GpuInkZoomDiagnostics.TraceThrottled("host-held-schedule",
                "host-held-schedule",
                $"delayMs={HeldPreviewSettleDelay.TotalMilliseconds:F0} " +
                DescribeZoomPreviewState(),
                80);
        }

        private void CancelHeldPreviewSettlement()
        {
            if (_heldPreviewSettleTimer?.IsEnabled == true)
            {
                GpuInkZoomDiagnostics.TraceThrottled("host-held-cancel",
                    "host-held-cancel",
                    DescribeZoomPreviewState(),
                    80);
            }
            _heldPreviewSettleTimer?.Stop();
        }

        private void OnHeldPreviewSettleTimerTick(object sender, EventArgs e)
        {
            _heldPreviewSettleTimer?.Stop();
            if (_disposed) return;
            if (_batchDepth > 0)
            {
                GpuInkZoomDiagnostics.Trace("host-held-timer",
                    $"reason=batch-delayed batch={_batchDepth} {DescribeZoomPreviewState()}");
                ScheduleHeldPreviewSettlement();
                return;
            }
            if (_visualPreviewActive || _selectionPreviewActive)
            {
                GpuInkZoomDiagnostics.Trace("host-held-timer",
                    $"reason=preview-active visual={_visualPreviewActive} " +
                    $"selection={_selectionPreviewActive} {DescribeZoomPreviewState()}");
                return;
            }
            if (_heldWorldPreview || _selectionPreviewHeld)
            {
                GpuInkZoomDiagnostics.Trace("host-held-timer",
                    $"reason=settle heldWorld={_heldWorldPreview} " +
                    $"selectionHeld={_selectionPreviewHeld} {DescribeZoomPreviewState()}");
                FlushNow();
            }
        }

        private void OnIdleReleaseTimerTick(object sender, EventArgs e)
        {
            _idleReleaseTimer?.Stop();
            if (_disposed || _inkCanvas.Strokes?.Count > 0 || _engine.PixelWidth == 0) return;
            ClearGpuVisual();
            _engine.ReleaseIdleSurfaces();
            _surfaceResizeNeeded = true;
            _fullRedrawNeeded = true;
        }

        private void ClearGpuVisual()
        {
            try
            {
                using (DrawingContext dc = _gpuVisual.RenderOpen()) { }
            }
            catch { }
            _lastDrawnSource = null;
            _lastDrawnWidth = 0;
            _lastDrawnHeight = 0;
        }

        private void ScheduleFlush()
        {
            if (_disposed || _batchDepth > 0 || _flushScheduled) return;
            _flushScheduled = true;
            _inkCanvas.Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
            {
                // 无论是否真的刷新都要复位标记：回调落在批处理期间时如果保留标记，
                // 之后所有 ScheduleFlush 都会被它挡住，墨迹要等到下一次直接 FlushNow 才出现。
                _flushScheduled = false;
                if (!_disposed && _batchDepth == 0)
                    FlushNow(settleHeldPreview: false);
            }));
        }

        private void DetachRendererFallback()
        {
            if (_disposed) return;
            FallbackReason = string.IsNullOrWhiteSpace(_engine?.LastFailureReason)
                ? "渲染器不可用"
                : _engine.LastFailureReason;
            LogHelper.WriteLogToFile("[GpuInk] 渲染器不可用，自动回退到 WPF InkPresenter", LogHelper.LogType.Warning);
            Dispose();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _selectionPreviewActive = false;
            _selectionPreviewHeld = false;
            _selectionPreviewDisplayed = false;
            _selectionBaseBitmap = null;
            _selectionPreviewBitmap = null;
            _selectionPreviewSources.Clear();
            _selectionPreviewSourceSet.Clear();
            _disposed = true;

            if (_idleReleaseTimer != null)
            {
                _idleReleaseTimer.Stop();
                _idleReleaseTimer.Tick -= OnIdleReleaseTimerTick;
                _idleReleaseTimer = null;
            }
            if (_heldPreviewSettleTimer != null)
            {
                _heldPreviewSettleTimer.Stop();
                _heldPreviewSettleTimer.Tick -= OnHeldPreviewSettleTimerTick;
                _heldPreviewSettleTimer = null;
            }
            _heldWorldPreview = false;
            InvalidateWorldPreview();

            try
            {
                if (_engine?.SharedD3DImage != null)
                    _engine.SharedD3DImage.IsFrontBufferAvailableChanged -= OnFrontBufferAvailableChanged;
            }
            catch { }

            try
            {
                _inkCanvas.StrokesReplaced -= OnStrokesReplaced;
                _inkCanvas.SizeChanged -= OnInkCanvasSizeChanged;
                _inkCanvas.IsVisibleChanged -= OnInkCanvasIsVisibleChanged;
            }
            catch { }

            if (_subscribedStrokes != null)
            {
                _subscribedStrokes.StrokesChanged -= OnStrokesChanged;
                _subscribedStrokes = null;
            }

            foreach (var stroke in _strokeCache.Keys)
                stroke.Invalidated -= OnStrokeInvalidated;
            _strokeCache.Clear();
            _dirtyStrokes.Clear();
            ClearPendingAppend();
            _sceneVersion++;

            ClearGpuVisual();
            try { _gpuVisual.Transform = null; } catch { }
            try { _rootVisual.Children.Remove(_gpuVisual); } catch { }
            try { _rendererStrokesProp.SetValue(_renderer, _inkCanvas.Strokes); } catch { }
            try
            {
                if (_inkPresenter != null)
                {
                    _inkPresenter.Opacity = 1;
                    _inkPresenter.InvalidateVisual();
                }
                _inkCanvas?.InvalidateVisual();
            }
            catch { }

            _engine?.Dispose();
        }
    }
}
