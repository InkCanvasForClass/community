using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Threading;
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
using Vortice.DirectComposition;
using Color4 = Vortice.Mathematics.Color4;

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
        private sealed class ZoomDiagSessionMetrics
        {
            public long RenderFrames;
            public long Inputs;
            public long ZoomInFrames;
            public long ZoomOutFrames;
            public long OtherFrames;
            public long LoadedTiles;
            public long UnloadedTiles;
            public long CompactedTiles;
            public long PresentSkippedFrames;
            public long SceneBuildsAtStart;
            public int PeakResidentTiles;
            public long PeakTextureBytes;
            public int PeakPendingTiles;
            public int MinTargetLevel = int.MaxValue;
            public int MaxTargetLevel = int.MinValue;
            public int Slow12Frames;
            public int Slow24Frames;
            public double MinScale = double.PositiveInfinity;
            public double MaxScale;
            public double HostTotalMs;
            public double HostMaxMs;
            public double StrokeCacheTotalMs;
            public double EngineTotalMs;
            public double EngineMaxMs;
            public double PrepareTotalMs;
            public double UnloadTotalMs;
            public double RequestTotalMs;
            public double LoadTotalMs;
            public double PlanTotalMs;
            public double TextureCreateTotalMs;
            public double BufferUploadTotalMs;
            public double TileDrawTotalMs;
            public double TileSetupTotalMs;
            public double TileFinalizeTotalMs;
            public double TileCleanupTotalMs;
            public double CompositeTotalMs;
            public double PresentTotalMs;
            public double MaxStrokeCacheMs;
            public double MaxPrepareMs;
            public double MaxUnloadMs;
            public double MaxRequestMs;
            public double MaxLoadMs;
            public double MaxPlanMs;
            public double MaxTextureCreateMs;
            public double MaxBufferUploadMs;
            public double MaxTileDrawMs;
            public double MaxTileSetupMs;
            public double MaxTileFinalizeMs;
            public double MaxTileCleanupMs;
            public double MaxCompositeMs;
            public double MaxPresentMs;
            public long MaxPrepareFrame;
            public long MaxRequestFrame;
            public long MaxLoadFrame;
            public long MaxPlanFrame;
            public long MaxTextureFrame;
            public long MaxTileDrawFrame;
            public long MaxCompositeFrame;
            public long MaxPresentFrame;
            public long MaxHostFrame;
            public string MaxHostDirection = string.Empty;
            public int MaxHostLevel;
            public int MaxHostLoaded;
            public int MaxHostUnloaded;
            public int MaxHostResidentBefore;
            public int MaxHostResidentAfter;
            public int MaxHostPending;

            public void Reset()
            {
                RenderFrames = 0;
                Inputs = 0;
                ZoomInFrames = 0;
                ZoomOutFrames = 0;
                OtherFrames = 0;
                LoadedTiles = 0;
                UnloadedTiles = 0;
                CompactedTiles = 0;
                PresentSkippedFrames = 0;
                SceneBuildsAtStart = 0;
                PeakResidentTiles = 0;
                PeakTextureBytes = 0;
                PeakPendingTiles = 0;
                MinTargetLevel = int.MaxValue;
                MaxTargetLevel = int.MinValue;
                Slow12Frames = 0;
                Slow24Frames = 0;
                MinScale = double.PositiveInfinity;
                MaxScale = 0;
                HostTotalMs = 0;
                HostMaxMs = 0;
                StrokeCacheTotalMs = 0;
                EngineTotalMs = 0;
                EngineMaxMs = 0;
                PrepareTotalMs = 0;
                UnloadTotalMs = 0;
                RequestTotalMs = 0;
                LoadTotalMs = 0;
                PlanTotalMs = 0;
                TextureCreateTotalMs = 0;
                BufferUploadTotalMs = 0;
                TileDrawTotalMs = 0;
                TileSetupTotalMs = 0;
                TileFinalizeTotalMs = 0;
                TileCleanupTotalMs = 0;
                CompositeTotalMs = 0;
                PresentTotalMs = 0;
                MaxStrokeCacheMs = 0;
                MaxPrepareMs = 0;
                MaxUnloadMs = 0;
                MaxRequestMs = 0;
                MaxLoadMs = 0;
                MaxPlanMs = 0;
                MaxTextureCreateMs = 0;
                MaxBufferUploadMs = 0;
                MaxTileDrawMs = 0;
                MaxTileSetupMs = 0;
                MaxTileFinalizeMs = 0;
                MaxTileCleanupMs = 0;
                MaxCompositeMs = 0;
                MaxPresentMs = 0;
                MaxPrepareFrame = 0;
                MaxRequestFrame = 0;
                MaxLoadFrame = 0;
                MaxPlanFrame = 0;
                MaxTextureFrame = 0;
                MaxTileDrawFrame = 0;
                MaxCompositeFrame = 0;
                MaxPresentFrame = 0;
                MaxHostFrame = 0;
                MaxHostDirection = string.Empty;
                MaxHostLevel = 0;
                MaxHostLoaded = 0;
                MaxHostUnloaded = 0;
                MaxHostResidentBefore = 0;
                MaxHostResidentAfter = 0;
                MaxHostPending = 0;
            }
        }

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
        private readonly Window _hostWindow;
        private readonly bool _savedInkPresenterClipToBounds;
        private readonly object _gpuContextGate = new object();

        private void WithGpuContext(Action action)
        {
            if (action == null) return;
            lock (_gpuContextGate)
                action();
        }

        private T WithGpuContext<T>(Func<T> action)
        {
            if (action == null) return default;
            lock (_gpuContextGate)
                return action();
        }

        private StrokeCollection _subscribedStrokes;
        private readonly Dictionary<Stroke, GpuStrokeCacheEntry> _strokeCache = new();
        private List<(Stroke Stroke, GpuStrokeCacheEntry Entry)>
            _orderedPreviewItemCache;
        private long _orderedPreviewItemSceneVersion = -1;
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
        private bool _gpuVisualHasDrawing;

        private double _dpiX = 1.0;
        private double _dpiY = 1.0;

        private bool _hasPreviewTransform;
        private Matrix _previewMatrix = Matrix.Identity;
        private bool _visualPreviewActive;
        private bool _dcompVisualPreviewActive;
        private bool _dcompTexturePreviewActive;
        private bool _dcompTexturePreviewFramePending;
        private bool _dcompTexturePreviewUsesWorld;
        private bool _dcompTexturePreviewNeedsFinalSettlement;
        private Rect _dcompTexturePreviewWorldBounds = Rect.Empty;
        private Matrix _dcompTexturePreviewBaseMatrix = Matrix.Identity;
        private Matrix _dcompTexturePreviewModelMatrix = Matrix.Identity;
        private long _lastDcompPreviewTransformTick;
        private long _lastDcompTileLoadTick;
        private Matrix _lastRenderedDcompPreviewMatrix = Matrix.Identity;
        private bool _hasLastRenderedDcompPreviewMatrix;
        private Rect _dcompViewportSnapshotBounds = Rect.Empty;
        private long _dcompViewportSnapshotSceneVersion = -1;
        private bool _dcompTexturePreviewResumedFromHeld;
        private bool _heldDcompTexturePreview;
        private Matrix _heldDcompPreviewBaseMatrix = Matrix.Identity;
        private bool _heldDcompPreviewUsesWorld;
        private Rect _heldDcompPreviewWorldBounds = Rect.Empty;
        private bool _heldDcompPreviewNeedsSettlement;
        private bool _previewRenderPending;
        private bool _previewRenderingHooked;
        private bool _dcompSelectionFramePending;
        private bool _lastPresentationAvailable;
        private bool _dcompSuppressedForWpfPreview;
        private bool _dcompSelectionPreviewActive;
        private bool _dcompSelectionGpuDirectActive;
        private bool _dcompHadExclusions;
        private long _selectionSurfaceGeneration;
        private long _dcompSelectionUploadGeneration = -1;
        private bool _dcompExactPreviewActive;
        private bool _dcompExactPreviewRegionPending;
        private RawRect _dcompExactPreviewDirtyPx;
        private RawRect _dcompExactPreviewLastBoundsPx;
        private bool _dcompLiveOverlayActive;
        private int _pinDirectCompositionPresenter;
        private bool _liveEraserOverlayActive;
        private readonly Dictionary<Stroke, GpuLiveStrokeCacheState> _dcompLiveStrokeCache = new();
        private readonly List<GpuLiveStrokeRenderItem> _dcompLiveRenderItems = new();
        private readonly HashSet<Stroke> _dcompLiveActiveStrokeSet = new();
        private readonly List<Stroke> _dcompLiveStaleStrokes = new();
        private readonly HashSet<Stroke> _lineEraseDimmedStrokes = new();
        private float _lineErasePreviewOpacity = 0.42f;
        private Func<IReadOnlyList<Int32Rect>> _dcompExclusionProvider;
        // Small scenes stay on the vector D3D path so repeated zoom never magnifies a
        // low-resolution cache. Bitmap preview is reserved for genuinely dense scenes.
        private const int VisualPreviewMinimumSegments = 4096;
        private const int VisualPreviewMinimumStrokes = 64;
        private const int DcompTileRefineLoadBudget = 24;
        private const int DcompTileActiveDragLoadBudget = 4;
        private const double DcompTileActiveDragTimeBudgetMs = 3.5;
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
        private readonly ZoomDiagSessionMetrics _zoomDiagSession = new();
        private bool _zoomDiagHasRenderedScale;
        private double _zoomDiagLastRenderedScale = 1.0;
        private double _zoomDiagLastRenderedRotation;
        private string _zoomDiagLastRenderedDirection = string.Empty;
        private long _zoomDiagLastRenderedTransformAttempts;
        private long _zoomDiagLastTileEventLogTick;
        private long _zoomDiagLastSlowFrameLogTick;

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
        // Adaptive delay bounds: fast hardware with light scenes settles promptly, while
        // low-end/software GPUs or dense pages keep the full continuous-zoom grace window.
        private static readonly TimeSpan MinHeldPreviewSettleDelay = TimeSpan.FromMilliseconds(380);
        private static readonly TimeSpan MaxHeldPreviewSettleDelay = TimeSpan.FromMilliseconds(650);
        private static readonly TimeSpan MinWheelGestureIdleDelay = TimeSpan.FromMilliseconds(320);
        private static readonly TimeSpan MaxWheelGestureIdleDelay = TimeSpan.FromMilliseconds(950);
        private static readonly TimeSpan IdleSurfaceReleaseDelay = TimeSpan.FromSeconds(15);

        internal static TimeSpan ComputeAdaptiveHeldPreviewSettleDelay(
            bool isHardware,
            double exactRenderMsEma,
            int sourceSegments)
        {
            if (!isHardware)
                return MaxHeldPreviewSettleDelay;
            double costScore = Math.Clamp((exactRenderMsEma - 10.0) / 35.0, 0.0, 1.0);
            double segScore = Math.Clamp((sourceSegments - 25_000.0) / 95_000.0, 0.0, 1.0);
            double load = Math.Max(costScore, segScore);
            double minMs = MinHeldPreviewSettleDelay.TotalMilliseconds;
            double maxMs = MaxHeldPreviewSettleDelay.TotalMilliseconds;
            return TimeSpan.FromMilliseconds(Math.Round(minMs + load * (maxMs - minMs)));
        }

        internal static TimeSpan ComputeAdaptiveWheelGestureIdleDelay(
            bool isHardware,
            double exactRenderMsEma,
            int sourceSegments)
        {
            if (!isHardware)
                return MaxWheelGestureIdleDelay;
            double costScore = Math.Clamp((exactRenderMsEma - 10.0) / 35.0, 0.0, 1.0);
            double segScore = Math.Clamp((sourceSegments - 25_000.0) / 95_000.0, 0.0, 1.0);
            double load = Math.Max(costScore, segScore);
            double minMs = MinWheelGestureIdleDelay.TotalMilliseconds;
            double maxMs = MaxWheelGestureIdleDelay.TotalMilliseconds;
            return TimeSpan.FromMilliseconds(Math.Round(minMs + load * (maxMs - minMs)));
        }

        internal TimeSpan GetAdaptiveHeldPreviewSettleDelay()
        {
            if (_engine == null)
                return MaxHeldPreviewSettleDelay;
            int segments = Math.Max(_engine.SceneSourceSegmentCount, _strokeCache.Count * 16);
            return ComputeAdaptiveHeldPreviewSettleDelay(
                _engine.IsHardware,
                _engine.ExactRenderMillisecondsEma,
                segments);
        }

        internal TimeSpan GetAdaptiveWheelGestureIdleDelay()
        {
            if (_engine == null)
                return MaxWheelGestureIdleDelay;
            int segments = Math.Max(_engine.SceneSourceSegmentCount, _strokeCache.Count * 16);
            return ComputeAdaptiveWheelGestureIdleDelay(
                _engine.IsHardware,
                _engine.ExactRenderMillisecondsEma,
                segments);
        }

        internal static string LastAttachFailureReason { get; private set; }
        internal string FallbackReason { get; private set; }

        public bool IsActive => !_disposed && _engine != null && _engine.IsHealthy;
        public bool IsHardware => _engine?.IsHardware == true;
        public bool UsingD3DImage => _engine?.UsingD3DImage == true;
        public bool UsingDirectComposition => _engine?.UsingDirectComposition == true;
        public bool UsingNativeHwndPresentation =>
            _engine?.UsingNativeHwndPresentation == true;
        internal bool UsingNativeComposition =>
            UsingDirectComposition || UsingNativeHwndPresentation;
        internal bool UsingNativeCompositionLayout =>
            _engine?.UsingNativeCompositionLayout == true;
        internal string DescribeVideoMemory() =>
            !_disposed && _engine != null
                ? _engine.DescribeVideoMemory()
                : GpuMemoryDiagnostics.Describe();
        internal IntPtr DirectCompositionTargetHandle =>
            _engine?.DirectCompositionTargetHandle ?? IntPtr.Zero;
        internal IntPtr NativeCompositionTargetHandle =>
            _engine?.NativeCompositionTargetHandle ?? IntPtr.Zero;
        internal IDCompositionDevice DirectCompositionDevice =>
            !_disposed ? _engine?.DirectCompositionDevice : null;
        internal IDCompositionDevice3 DirectCompositionDevice3 =>
            !_disposed ? _engine?.DirectCompositionDevice3 : null;
        internal IDCompositionVisual DirectCompositionWetInkHost =>
            !_disposed ? _engine?.DirectCompositionWetInkHost : null;

        internal GpuDCompHandoffTransaction ArmDirectCompositionHandoff(
            Action beforeCommit,
            Action rollback,
            Action afterCommit = null)
            => !_disposed
                ? _engine?.ArmDirectCompositionWetInkHandoff(beforeCommit, rollback, afterCommit)
                : null;

        internal void CancelDirectCompositionHandoff(GpuDCompHandoffTransaction transaction)
        {
            if (!_disposed)
                _engine?.CancelDirectCompositionWetInkHandoff(transaction);
            else
                transaction?.Cancel();
        }
        internal bool SetDirectCompositionBackground(Color4 color)
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.SetDirectCompositionBackground(color) == true;
        }
        internal bool SetNativeCompositionBackground(
            Color4 color,
            int pattern = 0,
            double dpiX = 1.0,
            double dpiY = 1.0)
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.SetNativeCompositionBackground(
                    color, pattern, dpiX, dpiY) == true;
        }
        internal bool SetNativeCompositionBackgroundBitmap(
            byte[] pixels,
            int pixelWidth,
            int pixelHeight)
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.SetNativeCompositionBackgroundBitmap(
                    pixels, pixelWidth, pixelHeight) == true;
        }
        internal bool EnsureDirectCompositionRootAttached()
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.EnsureDirectCompositionRootAttached() == true;
        }
        internal bool IsDirectCompositionVisible =>
            _engine?.IsDirectCompositionVisible == true;
        internal bool CanRenderDirectCompositionVideoPreview =>
            !_disposed && UsingDirectComposition;
        internal bool CanRenderNativeVideoPreview =>
            !_disposed && _engine?.CanRenderNativeVideoPreview == true;
        internal bool PresentNativeVideoFrame(
            IntPtr sharedHandle,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight)
        {
            lock (_gpuContextGate)
                return !_disposed
                       && _engine?.PresentNativeVideoFrame(
                           sharedHandle, sourceWidth, sourceHeight,
                           outputWidth, outputHeight) == true;
        }
        internal bool PresentNativeVideoFrame(
            IntPtr bgrxBuffer,
            int sourceWidth,
            int sourceHeight,
            int sourceStride,
            int outputWidth,
            int outputHeight)
        {
            lock (_gpuContextGate)
                return !_disposed
                       && _engine?.PresentNativeVideoFrame(
                           bgrxBuffer, sourceWidth, sourceHeight, sourceStride,
                           outputWidth, outputHeight) == true;
        }
        internal bool PresentNativeVideoFrame(
            IntPtr buffer,
            int sourceWidth,
            int sourceHeight,
            int sourceStride,
            GpuVideoPixelFormat format,
            bool topDown,
            int outputWidth,
            int outputHeight)
        {
            lock (_gpuContextGate)
                return !_disposed
                       && _engine?.PresentNativeVideoFrame(
                           buffer, sourceWidth, sourceHeight, sourceStride,
                           format, topDown, outputWidth, outputHeight) == true;
        }
        internal bool PresentDirectCompositionVideoFrame(
            IntPtr sharedHandle,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight)
        {
            lock (_gpuContextGate)
                return !_disposed
                       && _engine?.PresentDirectCompositionVideoFrame(
                           sharedHandle, sourceWidth, sourceHeight,
                           outputWidth, outputHeight) == true;
        }
        internal bool SetDirectCompositionVideoVisible(bool visible)
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.SetDirectCompositionVideoVisible(visible) == true;
        }
        internal bool SetNativeVideoVisible(bool visible)
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.SetNativeVideoVisible(visible) == true;
        }
        internal bool SetDirectCompositionVideoTransform(Matrix3x2 physicalTransform)
        {
            lock (_gpuContextGate)
                return !_disposed
                       && _engine?.SetDirectCompositionVideoTransform(physicalTransform) == true;
        }
        internal bool SetNativeVideoTransform(Matrix3x2 physicalTransform)
        {
            lock (_gpuContextGate)
                return !_disposed
                       && _engine?.SetNativeVideoTransform(physicalTransform) == true;
        }
        internal void ClearDirectCompositionVideo()
        {
            lock (_gpuContextGate)
                _engine?.ClearDirectCompositionVideo();
        }
        internal void ClearNativeVideo()
        {
            lock (_gpuContextGate)
                _engine?.ClearNativeVideo();
        }
        internal bool RefreshNativeVideoPresentation()
        {
            lock (_gpuContextGate)
                return !_disposed && _engine?.RefreshNativeVideoPresentation() == true;
        }
        internal System.Windows.Media.Imaging.BitmapSource CaptureDirectCompositionVideoFrame()
        {
            lock (_gpuContextGate)
                return !_disposed ? _engine?.CaptureDirectCompositionVideoFrame() : null;
        }
        internal System.Windows.Media.Imaging.BitmapSource CaptureDirectCompositionVideoOutputFrame()
        {
            lock (_gpuContextGate)
                return !_disposed ? _engine?.CaptureDirectCompositionVideoOutputFrame() : null;
        }
        internal System.Windows.Media.Imaging.BitmapSource CaptureNativeVideoFrame()
        {
            lock (_gpuContextGate)
                return !_disposed ? _engine?.CaptureNativeVideoFrame() : null;
        }
        internal System.Windows.Media.Imaging.BitmapSource CaptureNativeVideoOutputFrame()
        {
            lock (_gpuContextGate)
                return !_disposed ? _engine?.CaptureNativeVideoOutputFrame() : null;
        }
        internal bool UsesDirectCompositionLayout => _engine?.UsesDirectCompositionLayout == true;
        internal bool CanAcceptDirectCompositionLiveStrokes =>
            !_disposed && UsingDirectComposition && _engine.PixelWidth > 0
            && !_hasPreviewTransform && !_dcompVisualPreviewActive && !_dcompTexturePreviewActive
            && !_heldDcompTexturePreview && !_dcompExactPreviewActive
            && !_selectionPreviewActive && !_selectionPreviewHeld
            && !_dcompSelectionPreviewActive && !_visualPreviewActive;
        internal bool LastDirectCompositionLivePresentWasSkipped =>
            _engine?.LastDirectCompositionLivePresentWasSkipped == true;
        internal event Action PresentationStateChanged;
        public int CachedStrokeCount => _strokeCache.Count;
        public int BatchDepth => _batchDepth;
        public bool HasPendingWork => _fullRedrawNeeded || _hasDirtyRect
            || _dcompExactPreviewRegionPending || _dcompTexturePreviewFramePending
            || _dcompSelectionFramePending
            || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0 || _surfaceResizeNeeded;
        public bool HasPreviewTransform => _hasPreviewTransform;
        public bool IsSelectionPreviewActive => _selectionPreviewActive;
        public bool IsSelectionPreviewHeld => _selectionPreviewHeld;
        internal Transform VisualTransform => _gpuVisual.Transform;
        internal GpuInkD3D11Engine Engine => _engine;
        internal long VisualPreviewDrawCount => _visualPreviewDrawCount;
        internal bool LastSettleKeptHeldPreview => _lastSettleKeptHeldPreview;

        internal void SetOverlayExclusionProvider(Func<IReadOnlyList<Int32Rect>> provider)
        {
            _dcompExclusionProvider = provider;
            UpdateDCompViewportBounds();
        }

        internal bool UpdateDirectCompositionLiveStrokes(IReadOnlyList<Stroke> liveStrokes)
        {
            if (!CanAcceptDirectCompositionLiveStrokes)
            {
                ClearDirectCompositionLiveOverlay();
                return false;
            }
            if (liveStrokes == null || liveStrokes.Count == 0)
            {
                ClearDirectCompositionLiveOverlay();
                return false;
            }

            _dcompLiveRenderItems.Clear();
            _dcompLiveActiveStrokeSet.Clear();
            for (int i = 0; i < liveStrokes.Count; i++)
            {
                Stroke stroke = liveStrokes[i];
                if (stroke == null || stroke.StylusPoints == null
                    || stroke.StylusPoints.Count == 0)
                    continue;
                _dcompLiveActiveStrokeSet.Add(stroke);
                _dcompLiveStrokeCache.TryGetValue(stroke, out var state);
                GpuLiveStrokeRenderItem item = GpuStrokeCacheEntry.UpdateRealtime(stroke, ref state);
                if (state != null)
                    _dcompLiveStrokeCache[stroke] = state;
                else
                    _dcompLiveStrokeCache.Remove(stroke);
                if (item.Entry != null)
                    _dcompLiveRenderItems.Add(item);
            }
            if (_dcompLiveStrokeCache.Count > _dcompLiveActiveStrokeSet.Count)
            {
                _dcompLiveStaleStrokes.Clear();
                foreach (Stroke cached in _dcompLiveStrokeCache.Keys)
                {
                    if (!_dcompLiveActiveStrokeSet.Contains(cached))
                        _dcompLiveStaleStrokes.Add(cached);
                }
                for (int i = 0; i < _dcompLiveStaleStrokes.Count; i++)
                    _dcompLiveStrokeCache.Remove(_dcompLiveStaleStrokes[i]);
                _dcompLiveStaleStrokes.Clear();
            }
            _dcompLiveActiveStrokeSet.Clear();

            if (_dcompLiveRenderItems.Count == 0)
            {
                ClearDirectCompositionLiveOverlay();
                return false;
            }

            bool rendered = WithGpuContext(() =>
                _engine.RenderDirectCompositionLiveStrokes(
                    _dcompLiveRenderItems, _dpiX, _dpiY));
            _dcompLiveRenderItems.Clear();
            NotifyPresentationStateIfChanged();
            if (rendered)
            {
                _dcompLiveOverlayActive = true;
                return true;
            }

            ClearDirectCompositionLiveOverlay();
            return false;
        }

        internal void ClearDirectCompositionLiveOverlay()
        {
            _dcompLiveStrokeCache.Clear();
            _dcompLiveRenderItems.Clear();
            _dcompLiveActiveStrokeSet.Clear();
            _dcompLiveStaleStrokes.Clear();
            if (!_dcompLiveOverlayActive)
                return;
            _dcompLiveOverlayActive = false;
            WithGpuContext(() => _engine.ClearDirectCompositionLiveOverlay());
            NotifyPresentationStateIfChanged();
        }

        /// <summary>
        /// Hosted WinRT InkPresenter holds DirectComposition visuals created from this
        /// host's device/root visual. Keep the presenter alive across empty-surface release
        /// so clearing the canvas cannot invalidate the shared DComp objects under WinRT.
        /// </summary>
        internal void SetDirectCompositionPresenterKeepAlive(bool keep)
        {
            Volatile.Write(ref _pinDirectCompositionPresenter, keep ? 1 : 0);
        }

        private bool IsDirectCompositionPresenterPinned =>
            Volatile.Read(ref _pinDirectCompositionPresenter) != 0;

        internal bool HasActiveLiveOverlay =>
            _dcompLiveOverlayActive || _liveEraserOverlayActive || _engine?.HasActiveLiveOverlay == true;

        /// <summary>
        /// Renders live area/palm eraser strokes onto the presentation surface using GPU
        /// premultiplied destination-out without mutating <c>_l2WorkTexture</c> or splitting
        /// strokes during drag. Works across DirectComposition, D3DImage, and WriteableBitmap.
        /// </summary>
        internal bool UpdateLiveEraserStrokes(IReadOnlyList<Stroke> eraserStrokes)
        {
            if (_disposed || !IsActive
                || _hasPreviewTransform || _dcompVisualPreviewActive || _dcompTexturePreviewActive
                || _heldDcompTexturePreview || _dcompExactPreviewActive
                || _selectionPreviewActive || _selectionPreviewHeld
                || _dcompSelectionPreviewActive || _visualPreviewActive)
            {
                ClearLiveEraserStrokes(presentRestore: true);
                return false;
            }
            if (eraserStrokes == null || eraserStrokes.Count == 0)
            {
                ClearLiveEraserStrokes(presentRestore: true);
                return false;
            }

            if (_batchDepth == 0 && (_fullRedrawNeeded || _hasDirtyRect || _dirtyStrokes.Count > 0
                || _pendingAppend.Count > 0 || _surfaceResizeNeeded))
            {
                FlushNow();
            }
            if (!IsActive || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0)
            {
                ClearLiveEraserStrokes(presentRestore: false);
                return false;
            }

            var items = new List<(Stroke, GpuStrokeCacheEntry)>(eraserStrokes.Count);
            for (int i = 0; i < eraserStrokes.Count; i++)
            {
                Stroke stroke = eraserStrokes[i];
                if (stroke == null || stroke.StylusPoints == null || stroke.StylusPoints.Count == 0)
                    continue;
                var entry = GpuStrokeCacheEntry.Build(stroke, realtimeRawPoints: true);
                if (entry == null || entry.IsEmpty || entry.Kind == GpuStrokeKind.D2DFallback)
                    continue;
                entry.IsErase = true;
                entry.Opacity = 1f;
                items.Add((stroke, entry));
            }
            if (items.Count == 0)
            {
                ClearLiveEraserStrokes(presentRestore: true);
                return false;
            }

            bool rendered = WithGpuContext(() =>
                _engine.RenderLiveOverlayStrokes(items, _dpiX, _dpiY));
            NotifyPresentationStateIfChanged();
            if (rendered)
            {
                _liveEraserOverlayActive = true;
                return true;
            }

            ClearLiveEraserStrokes(presentRestore: true);
            return false;
        }

        internal void ClearLiveEraserStrokes(bool presentRestore = true)
        {
            if (!_liveEraserOverlayActive && _engine?.HasActiveLiveOverlay != true)
                return;
            _liveEraserOverlayActive = false;
            if (_engine != null)
                WithGpuContext(() => _engine.ClearLiveOverlay(presentRestore));
            if (presentRestore)
                NotifyPresentationStateIfChanged();
        }

        /// <summary>
        /// Marks strokes crossed by the line eraser so GPU renders them in-place at reduced
        /// opacity in their exact Z-order until pointer release deletes them in one batch.
        /// </summary>
        internal bool SetLineErasePreviewStrokes(
            IReadOnlyCollection<Stroke> strokes,
            float previewOpacity = 0.42f,
            bool flushImmediately = true)
        {
            if (_disposed || !IsActive)
                return false;

            float clampedOpacity = Math.Clamp(previewOpacity, 0.05f, 1f);
            bool opacityChanged = Math.Abs(_lineErasePreviewOpacity - clampedOpacity) > 1e-4f;
            _lineErasePreviewOpacity = clampedOpacity;

            var targetSet = strokes == null || strokes.Count == 0
                ? null
                : new HashSet<Stroke>(strokes);

            bool changed = false;
            if (_lineEraseDimmedStrokes.Count > 0)
            {
                var toRestore = new List<Stroke>();
                foreach (Stroke existing in _lineEraseDimmedStrokes)
                {
                    if (targetSet == null || !targetSet.Contains(existing))
                        toRestore.Add(existing);
                }
                for (int i = 0; i < toRestore.Count; i++)
                {
                    Stroke stroke = toRestore[i];
                    _lineEraseDimmedStrokes.Remove(stroke);
                    if (_strokeCache.TryGetValue(stroke, out var entry))
                    {
                        entry.OpacityMultiplier = 1f;
                        UnionDirtyDip(entry.DipBounds);
                        changed = true;
                    }
                }
            }

            if (targetSet != null)
            {
                foreach (Stroke stroke in targetSet)
                {
                    if (stroke == null) continue;
                    bool added = _lineEraseDimmedStrokes.Add(stroke);
                    if (!_strokeCache.TryGetValue(stroke, out var entry)
                        && _inkCanvas?.Strokes?.Contains(stroke) == true)
                    {
                        entry = GpuStrokeCacheEntry.Build(stroke);
                        _strokeCache[stroke] = entry;
                        stroke.Invalidated += OnStrokeInvalidated;
                    }
                    if (entry != null && (added || opacityChanged || Math.Abs(entry.OpacityMultiplier - clampedOpacity) > 1e-4f))
                    {
                        entry.OpacityMultiplier = clampedOpacity;
                        UnionDirtyDip(entry.DipBounds);
                        changed = true;
                    }
                }
            }

            if (changed)
            {
                InvalidateOrderedPreviewItemCache();
                InvalidateViewportPreview();
                if (_worldPreviewValid) InvalidateWorldPreview();
                PromotePendingAppendToDirtyRect();
                _sceneVersion++;
                if (flushImmediately && _batchDepth == 0)
                    FlushNow();
                else
                    ScheduleFlush();
            }
            return true;
        }

        internal void ClearLineErasePreviewStrokes(bool flushImmediately = true)
        {
            if (_lineEraseDimmedStrokes.Count == 0)
                return;
            SetLineErasePreviewStrokes(null, _lineErasePreviewOpacity, flushImmediately);
        }

        private void ApplyLineEraseDimming(Stroke stroke, GpuStrokeCacheEntry entry)
        {
            if (stroke != null && entry != null && _lineEraseDimmedStrokes.Contains(stroke))
                entry.OpacityMultiplier = _lineErasePreviewOpacity;
        }

        internal string DescribeZoomPreviewState()
        {
            int pixelWidth = _engine?.PixelWidth ?? 0;
            int pixelHeight = _engine?.PixelHeight ?? 0;
            long sceneBuilds = _engine?.SceneCacheBuildCount ?? -1;
            int sceneSegments = _engine?.SceneSourceSegmentCount ?? -1;
            bool pending = _fullRedrawNeeded || _hasDirtyRect || _surfaceResizeNeeded
                || _dcompExactPreviewRegionPending || _dcompTexturePreviewFramePending
                || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0;
            string transform = _gpuVisual.Transform == null
                ? "null"
                : GpuInkZoomDiagnostics.Matrix(_gpuVisual.Transform.Value);
            return
                $"gpu(active={IsActive} hw={IsHardware} d3d={UsingD3DImage} dcomp={UsingDirectComposition} " +
                $"dcompVisual={_dcompVisualPreviewActive} dcompTexture={_dcompTexturePreviewActive} " +
                $"heldDcomp={_heldDcompTexturePreview} " +
                $"dcompSelection={_dcompSelectionPreviewActive} " +
                $"selectionPending={_dcompSelectionFramePending} " +
                $"dcompExact={_dcompExactPreviewActive} dcompLive={_dcompLiveOverlayActive} " +
                $"dcompTiles={_engine?.DirectCompositionResidentTileCount ?? -1}/" +
                $"{_engine?.DirectCompositionPendingTileCount ?? -1} " +
                $"size={pixelWidth}x{pixelHeight} " +
                $"bitmapGen={_engine?.ExactFullRenderGeneration ?? -1} " +
                $"worldBuilds={_engine?.DirectCompositionWorldPreviewBuildCount ?? -1} " +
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
            GpuInkD3D11Engine engine,
            Window hostWindow)
        {
            _inkCanvas = inkCanvas;
            _inkPresenter = inkPresenter;
            _renderer = renderer;
            _rendererStrokesProp = rendererStrokesProp;
            _rootVisual = rootVisual;
            _engine = engine;
            _hostWindow = hostWindow;

            _gpuVisual = new DrawingVisual();
            _savedInkPresenterClipToBounds = _inkPresenter.ClipToBounds;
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
            if (_hostWindow != null)
            {
                _hostWindow.LocationChanged += OnHostWindowViewportChanged;
                _hostWindow.SizeChanged += OnHostWindowViewportChanged;
                _hostWindow.StateChanged += OnHostWindowViewportChanged;
                _hostWindow.DpiChanged += OnHostWindowDpiChanged;
                _hostWindow.IsVisibleChanged += OnHostWindowVisibilityChanged;
                _inkCanvas.LayoutUpdated += OnInkCanvasLayoutUpdated;
            }
            SubscribeStrokes(_inkCanvas.Strokes);
            RebuildCache();
            UpdateDCompViewportBounds();
            ScheduleFlush();
        }

        public static GpuInkCanvasHost TryAttach(
            InkCanvas inkCanvas,
            IntPtr directCompositionTargetOverride = default)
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

                Window hostWindow = Window.GetWindow(inkCanvas);
                if (hostWindow != null)
                {
                    IntPtr targetHwnd = directCompositionTargetOverride != IntPtr.Zero
                        ? directCompositionTargetOverride
                        : new WindowInteropHelper(hostWindow).Handle;
                    if (directCompositionTargetOverride != IntPtr.Zero)
                        engine.TryEnableNativePresentation(targetHwnd);
                    else
                        engine.TryEnableDirectComposition(targetHwnd);
                }

                return new GpuInkCanvasHost(
                    inkCanvas,
                    presenter,
                    renderer,
                    strokesProp,
                    rootVisual,
                    engine,
                    hostWindow);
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
                if (_dcompSelectionFramePending
                    && UsingDirectComposition
                    && _dcompSelectionPreviewActive
                    && (_selectionPreviewBitmap != null || _dcompSelectionGpuDirectActive))
                {
                    HookPreviewRendering();
                }
                if (_previewRenderPending && _hasPreviewTransform)
                {
                    HookPreviewRendering();
                }
                bool dcompHeldNeedsSettlement =
                    _heldDcompTexturePreview && _heldDcompPreviewNeedsSettlement;
                if (_heldWorldPreview || _heldDcompTexturePreview
                    || _selectionPreviewActive || _selectionPreviewHeld)
                {
                    if (_heldWorldPreview || dcompHeldNeedsSettlement
                        || _selectionPreviewHeld)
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
            if (_heldWorldPreview || _heldDcompTexturePreview
                || _selectionPreviewActive || _selectionPreviewHeld) return;
            FlushNow();
        }

        /// <summary>Pre-builds the gesture-time world bitmap after a page restore.</summary>
        public void WarmPreviewCache()
        {
            if (_disposed || _batchDepth > 0 || _selectionPreviewActive || _selectionPreviewHeld) return;
            if (HasPendingWork) FlushNow();
            if (UsingDirectComposition) return;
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
            ClearDirectCompositionLiveOverlay();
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

            if (_heldDcompTexturePreview)
                SettleHeldPreviewNow();
            else
                CancelHeldPreviewSettlement();

            if ((_selectionPreviewBitmap != null || _dcompSelectionGpuDirectActive)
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
                && (_selectionPreviewBitmap != null || _dcompSelectionGpuDirectActive))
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
                || !_selectionPreviewDisplayed
                || (_selectionPreviewBitmap == null && !_dcompSelectionGpuDirectActive))
                return;
            long started = GpuInkZoomDiagnostics.StartTiming();
            long frame = ++_zoomDiagSelectionFrames;
            _selectionPreviewMatrix = Matrix.Multiply(_selectionTransformBaseline, deltaFromGestureStart);
            if (UsingDirectComposition && _dcompSelectionPreviewActive)
                QueueDirectCompositionSelectionRender();
            else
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
            lock (_gpuContextGate)
            {
            if (_disposed || (!_selectionPreviewActive && !_selectionPreviewHeld
                && !_selectionPreviewDisplayed))
                return;
            GpuInkZoomDiagnostics.Trace("host-selection-cancel",
                $"restoreEngine={restoreEngineVisual} frames={_zoomDiagSelectionFrames} " +
                $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                DescribeZoomPreviewState());
            if (_dcompSelectionPreviewActive)
            {
                if (restoreEngineVisual)
                    _engine.EndDirectCompositionSelectionPreview();
                else
                    _engine.RequestDirectCompositionSelectionRestoreAfterNextPresent();
                _dcompSelectionPreviewActive = false;
                _dcompSelectionUploadGeneration = -1;
            }
            _dcompSelectionFramePending = false;
            ClearSelectionPreviewData();
            if (!_previewRenderPending)
                UnhookPreviewRendering();
            if (restoreEngineVisual)
                RestoreEngineVisual();
            else
                ClearGpuVisual();
            }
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
            _dcompSelectionFramePending = false;
            _dcompSelectionGpuDirectActive = false;
        }

        private void BeginZoomDiagTransformSession()
        {
            _zoomDiagPreviewSession++;
            _zoomDiagTransformSessionFrames = 0;
            _zoomDiagTransformActiveFrames = 0;
            _zoomDiagTransformSessionActive = true;
            _zoomDiagLastTransformOutcome = string.Empty;
            _zoomDiagSession.Reset();
            _zoomDiagSession.SceneBuildsAtStart =
                _engine?.SceneCacheBuildCount ?? 0;
            _zoomDiagHasRenderedScale = false;
            _zoomDiagLastRenderedDirection = string.Empty;
            _zoomDiagLastRenderedTransformAttempts =
                Math.Max(0, _zoomDiagTransformAttempts - 1);
            _zoomDiagLastTileEventLogTick = 0;
            _zoomDiagLastSlowFrameLogTick = 0;
        }

        private void TraceZoomDiagTransform(string outcome, Matrix matrix, long started,
            string detail, bool beginSession)
        {
            double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(started);
            bool startedSession = beginSession || !_zoomDiagTransformSessionActive;
            if (startedSession) BeginZoomDiagTransformSession();
            _zoomDiagTransformSessionFrames++;
            if (outcome == "visual-transform"
                || outcome == "selection-layered-transform"
                || outcome == "dcomp-visual-transform")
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

        private void TraceDirectCompositionZoomFrame(
            long inputs,
            int tileLoadBudget,
            double strokeCacheMs,
            double hostFrameMs,
            int sceneSegments)
        {
            var metrics = _engine.LastDirectCompositionPreviewMetrics;
            double scale = MatrixScale(_previewMatrix);
            double rotation = MatrixRotation(_previewMatrix);
            double previousScale = _zoomDiagHasRenderedScale
                ? _zoomDiagLastRenderedScale
                : MatrixScale(_dcompTexturePreviewBaseMatrix);
            if (!(previousScale > 1e-6))
                previousScale = 1.0;
            string direction;
            if (scale > previousScale * 1.0005)
            {
                direction = "zoom-in";
            }
            else if (scale < previousScale / 1.0005)
            {
                direction = "zoom-out";
            }
            else if (!_zoomDiagHasRenderedScale)
            {
                direction = "steady";
            }
            else
            {
                double rotationDelta = Math.Abs(
                    NormalizeDegrees(rotation - _zoomDiagLastRenderedRotation));
                direction = rotationDelta > 0.05 ? "rotate" : "steady";
            }

            bool directionChanged = !string.Equals(
                direction,
                _zoomDiagLastRenderedDirection,
                StringComparison.Ordinal);
            _zoomDiagSession.RenderFrames++;
            _zoomDiagSession.Inputs += Math.Max(0, inputs);
            if (direction == "zoom-in")
                _zoomDiagSession.ZoomInFrames++;
            else if (direction == "zoom-out")
                _zoomDiagSession.ZoomOutFrames++;
            else
                _zoomDiagSession.OtherFrames++;
            _zoomDiagSession.LoadedTiles += metrics.LoadedTiles;
            _zoomDiagSession.UnloadedTiles += metrics.UnloadedTiles;
            _zoomDiagSession.CompactedTiles += metrics.CompactedTiles;
            if (metrics.PresentSkipped > 0)
                _zoomDiagSession.PresentSkippedFrames++;
            if (metrics.ResidentAfter > _zoomDiagSession.PeakResidentTiles)
                _zoomDiagSession.PeakResidentTiles = metrics.ResidentAfter;
            if (metrics.ResidentTextureBytes > _zoomDiagSession.PeakTextureBytes)
                _zoomDiagSession.PeakTextureBytes = metrics.ResidentTextureBytes;
            if (metrics.PendingTiles > _zoomDiagSession.PeakPendingTiles)
                _zoomDiagSession.PeakPendingTiles = metrics.PendingTiles;
            if (metrics.TargetRasterScale > 0)
            {
                _zoomDiagSession.MinTargetLevel = Math.Min(
                    _zoomDiagSession.MinTargetLevel, metrics.TargetLevel);
                _zoomDiagSession.MaxTargetLevel = Math.Max(
                    _zoomDiagSession.MaxTargetLevel, metrics.TargetLevel);
            }
            _zoomDiagSession.MinScale = Math.Min(_zoomDiagSession.MinScale, scale);
            _zoomDiagSession.MaxScale = Math.Max(_zoomDiagSession.MaxScale, scale);
            _zoomDiagSession.HostTotalMs += hostFrameMs;
            if (hostFrameMs > _zoomDiagSession.HostMaxMs)
            {
                _zoomDiagSession.HostMaxMs = hostFrameMs;
                _zoomDiagSession.MaxHostFrame = _zoomDiagSession.RenderFrames;
                _zoomDiagSession.MaxHostDirection = direction;
                _zoomDiagSession.MaxHostLevel = metrics.TargetLevel;
                _zoomDiagSession.MaxHostLoaded = metrics.LoadedTiles;
                _zoomDiagSession.MaxHostUnloaded = metrics.UnloadedTiles;
                _zoomDiagSession.MaxHostResidentBefore = metrics.ResidentBefore;
                _zoomDiagSession.MaxHostResidentAfter = metrics.ResidentAfter;
                _zoomDiagSession.MaxHostPending = metrics.PendingTiles;
            }
            _zoomDiagSession.StrokeCacheTotalMs += strokeCacheMs;
            _zoomDiagSession.MaxStrokeCacheMs = Math.Max(
                _zoomDiagSession.MaxStrokeCacheMs, strokeCacheMs);
            _zoomDiagSession.EngineTotalMs += metrics.TotalMs;
            _zoomDiagSession.EngineMaxMs = Math.Max(
                _zoomDiagSession.EngineMaxMs, metrics.TotalMs);
            _zoomDiagSession.PrepareTotalMs += metrics.PrepareMs;
            if (metrics.PrepareMs > _zoomDiagSession.MaxPrepareMs)
            {
                _zoomDiagSession.MaxPrepareMs = metrics.PrepareMs;
                _zoomDiagSession.MaxPrepareFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.UnloadTotalMs += metrics.UnloadMs;
            _zoomDiagSession.MaxUnloadMs = Math.Max(
                _zoomDiagSession.MaxUnloadMs, metrics.UnloadMs);
            _zoomDiagSession.RequestTotalMs += metrics.RequestMs;
            if (metrics.RequestMs > _zoomDiagSession.MaxRequestMs)
            {
                _zoomDiagSession.MaxRequestMs = metrics.RequestMs;
                _zoomDiagSession.MaxRequestFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.LoadTotalMs += metrics.LoadMs;
            if (metrics.LoadMs > _zoomDiagSession.MaxLoadMs)
            {
                _zoomDiagSession.MaxLoadMs = metrics.LoadMs;
                _zoomDiagSession.MaxLoadFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.PlanTotalMs += metrics.PlanMs;
            if (metrics.PlanMs > _zoomDiagSession.MaxPlanMs)
            {
                _zoomDiagSession.MaxPlanMs = metrics.PlanMs;
                _zoomDiagSession.MaxPlanFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.TextureCreateTotalMs += metrics.TextureCreateMs;
            if (metrics.TextureCreateMs > _zoomDiagSession.MaxTextureCreateMs)
            {
                _zoomDiagSession.MaxTextureCreateMs = metrics.TextureCreateMs;
                _zoomDiagSession.MaxTextureFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.BufferUploadTotalMs += metrics.BufferUploadMs;
            _zoomDiagSession.MaxBufferUploadMs = Math.Max(
                _zoomDiagSession.MaxBufferUploadMs, metrics.BufferUploadMs);
            _zoomDiagSession.TileDrawTotalMs += metrics.TileDrawMs;
            if (metrics.TileDrawMs > _zoomDiagSession.MaxTileDrawMs)
            {
                _zoomDiagSession.MaxTileDrawMs = metrics.TileDrawMs;
                _zoomDiagSession.MaxTileDrawFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.TileSetupTotalMs += metrics.TileSetupMs;
            _zoomDiagSession.MaxTileSetupMs = Math.Max(
                _zoomDiagSession.MaxTileSetupMs, metrics.TileSetupMs);
            _zoomDiagSession.TileFinalizeTotalMs += metrics.TileFinalizeMs;
            _zoomDiagSession.MaxTileFinalizeMs = Math.Max(
                _zoomDiagSession.MaxTileFinalizeMs, metrics.TileFinalizeMs);
            _zoomDiagSession.TileCleanupTotalMs += metrics.TileCleanupMs;
            _zoomDiagSession.MaxTileCleanupMs = Math.Max(
                _zoomDiagSession.MaxTileCleanupMs, metrics.TileCleanupMs);
            _zoomDiagSession.CompositeTotalMs += metrics.CompositeMs;
            if (metrics.CompositeMs > _zoomDiagSession.MaxCompositeMs)
            {
                _zoomDiagSession.MaxCompositeMs = metrics.CompositeMs;
                _zoomDiagSession.MaxCompositeFrame = _zoomDiagSession.RenderFrames;
            }
            _zoomDiagSession.PresentTotalMs += metrics.PresentMs;
            if (metrics.PresentMs > _zoomDiagSession.MaxPresentMs)
            {
                _zoomDiagSession.MaxPresentMs = metrics.PresentMs;
                _zoomDiagSession.MaxPresentFrame = _zoomDiagSession.RenderFrames;
            }
            if (hostFrameMs >= 12)
                _zoomDiagSession.Slow12Frames++;
            if (hostFrameMs >= 24)
                _zoomDiagSession.Slow24Frames++;

            long frame = _zoomDiagSession.RenderFrames;
            bool sampled = GpuInkZoomDiagnostics.ShouldTraceSample(
                frame, firstSamples: 4, every: 8);
            bool tileEvent = metrics.LoadedTiles > 0
                || metrics.UnloadedTiles > 0;
            long nowTick = Environment.TickCount64;
            bool tileEventDue = tileEvent
                && (_zoomDiagLastTileEventLogTick == 0
                    || nowTick - _zoomDiagLastTileEventLogTick >= 100);
            bool slowFrame = hostFrameMs >= 12 || metrics.TotalMs >= 12;
            bool slowFrameDue = slowFrame
                && (_zoomDiagLastSlowFrameLogTick == 0
                    || nowTick - _zoomDiagLastSlowFrameLogTick >= 250);
            bool interesting = directionChanged
                || tileEventDue
                || metrics.CapacityReached
                || slowFrameDue;
            if (sampled || interesting)
            {
                if (tileEventDue)
                    _zoomDiagLastTileEventLogTick = nowTick;
                if (slowFrameDue)
                    _zoomDiagLastSlowFrameLogTick = nowTick;
                GpuInkZoomDiagnostics.Trace(
                    "dcomp-zoom-frame",
                    $"session={_zoomDiagPreviewSession} frame={frame} " +
                    $"engineFrame={metrics.Frame} inputs={inputs} dir={direction} " +
                    $"scale={GpuInkZoomDiagnostics.Number(scale, "F4")} " +
                    $"rot={GpuInkZoomDiagnostics.Number(rotation, "F2")}deg " +
                    $"tx={GpuInkZoomDiagnostics.Number(_previewMatrix.OffsetX)} " +
                    $"ty={GpuInkZoomDiagnostics.Number(_previewMatrix.OffsetY)} " +
                    $"screen={_engine.PixelWidth}x{_engine.PixelHeight} " +
                    $"sceneSegments={sceneSegments} " +
                    $"level={metrics.TargetLevel} " +
                    $"raster={GpuInkZoomDiagnostics.Number(metrics.TargetRasterScale, "F4")} " +
                    $"tileBudget={tileLoadBudget} " +
                    $"hostMs={GpuInkZoomDiagnostics.Number(hostFrameMs)} " +
                    $"cacheMs={GpuInkZoomDiagnostics.Number(strokeCacheMs)} " +
                    $"engineMs={GpuInkZoomDiagnostics.Number(metrics.TotalMs)} " +
                    $"prepareMs={GpuInkZoomDiagnostics.Number(metrics.PrepareMs)} " +
                    $"unloadMs={GpuInkZoomDiagnostics.Number(metrics.UnloadMs)} " +
                    $"requestMs={GpuInkZoomDiagnostics.Number(metrics.RequestMs)} " +
                    $"loadMs={GpuInkZoomDiagnostics.Number(metrics.LoadMs)} " +
                    $"planMs={GpuInkZoomDiagnostics.Number(metrics.PlanMs)} " +
                    $"textureMs={GpuInkZoomDiagnostics.Number(metrics.TextureCreateMs)} " +
                    $"uploadMs={GpuInkZoomDiagnostics.Number(metrics.BufferUploadMs)} " +
                    $"tileDrawMs={GpuInkZoomDiagnostics.Number(metrics.TileDrawMs)} " +
                    $"tileSetupMs={GpuInkZoomDiagnostics.Number(metrics.TileSetupMs)} " +
                    $"tileFinalizeMs={GpuInkZoomDiagnostics.Number(metrics.TileFinalizeMs)} " +
                    $"tileCleanupMs={GpuInkZoomDiagnostics.Number(metrics.TileCleanupMs)} " +
                    $"compositeMs={GpuInkZoomDiagnostics.Number(metrics.CompositeMs)} " +
                    $"presentMs={GpuInkZoomDiagnostics.Number(metrics.PresentMs)} " +
                    $"loaded={metrics.LoadedTiles} unloaded={metrics.UnloadedTiles} " +
                    $"compacted={metrics.CompactedTiles} " +
                    $"compaction={metrics.CompactionActive} " +
                    $"presentSkipped={metrics.PresentSkipped} " +
                    $"resident={metrics.ResidentBefore}->{metrics.ResidentAfter} " +
                    $"textures={metrics.ResidentTextures} " +
                    $"textureMiB={GpuInkZoomDiagnostics.Number(metrics.ResidentTextureBytes / 1048576.0, "F2")} " +
                    $"visible={metrics.VisibleTiles} requests={metrics.RequestedTiles} " +
                    $"pending={metrics.PendingTiles} plans={metrics.PlanCount} " +
                    $"plansBuilt={metrics.PlansBuilt} planSegments={metrics.PlanSegments} " +
                    $"coveredSkip={metrics.CoveredTileSkips} " +
                    $"capacity={metrics.CapacityReached}");
            }
            if (hostFrameMs >= 24)
            {
                GpuInkZoomDiagnostics.WarningThrottled(
                    "dcomp-zoom-frame-slow",
                    "dcomp-zoom-frame-slow",
                    $"session={_zoomDiagPreviewSession} frame={frame} inputs={inputs} " +
                    $"dir={direction} scale={GpuInkZoomDiagnostics.Number(scale, "F4")} " +
                    $"hostMs={GpuInkZoomDiagnostics.Number(hostFrameMs)} " +
                    $"engineMs={GpuInkZoomDiagnostics.Number(metrics.TotalMs)} " +
                    $"prepareMs={GpuInkZoomDiagnostics.Number(metrics.PrepareMs)} " +
                    $"loadMs={GpuInkZoomDiagnostics.Number(metrics.LoadMs)} " +
                    $"planMs={GpuInkZoomDiagnostics.Number(metrics.PlanMs)} " +
                    $"presentMs={GpuInkZoomDiagnostics.Number(metrics.PresentMs)} " +
                    $"loaded={metrics.LoadedTiles} resident={metrics.ResidentBefore}->{metrics.ResidentAfter} " +
                    $"compacted={metrics.CompactedTiles} " +
                    $"compaction={metrics.CompactionActive} pending={metrics.PendingTiles}",
                    250);
            }

            _zoomDiagHasRenderedScale = true;
            _zoomDiagLastRenderedScale = scale;
            _zoomDiagLastRenderedRotation = rotation;
            _zoomDiagLastRenderedDirection = direction;
        }

        private static double MatrixScale(Matrix matrix)
        {
            double determinant =
                matrix.M11 * matrix.M22 - matrix.M12 * matrix.M21;
            return Math.Sqrt(Math.Abs(determinant));
        }

        private static double MatrixRotation(Matrix matrix) =>
            Math.Atan2(matrix.M12, matrix.M11) * 180.0 / Math.PI;

        private static double NormalizeDegrees(double angle)
        {
            while (angle > 180.0) angle -= 360.0;
            while (angle < -180.0) angle += 360.0;
            return angle;
        }

        private void EndZoomDiagTransformSession(string reason)
        {
            if (!_zoomDiagTransformSessionActive) return;
            string summary = FormatZoomDiagSessionSummary(reason);
            if (!string.IsNullOrEmpty(summary))
                GpuInkZoomDiagnostics.Trace("dcomp-zoom-summary", summary);
            GpuInkZoomDiagnostics.Trace("host-preview-session-end",
                $"session={_zoomDiagPreviewSession} reason={reason} " +
                $"frames={_zoomDiagTransformSessionFrames} activeFrames={_zoomDiagTransformActiveFrames} " +
                $"{DescribeZoomPreviewState()}");
            _zoomDiagTransformSessionActive = false;
            _zoomDiagTransformSessionFrames = 0;
            _zoomDiagTransformActiveFrames = 0;
            _zoomDiagLastTransformOutcome = string.Empty;
            _zoomDiagHasRenderedScale = false;
            _zoomDiagLastRenderedDirection = string.Empty;
        }

        internal string FormatZoomDiagSessionSummary(string reason)
        {
            int renderFrames = (int)_zoomDiagSession.RenderFrames;
            if (renderFrames <= 0)
                return string.Empty;
            double hostAverage = _zoomDiagSession.HostTotalMs / renderFrames;
            double engineAverage = _zoomDiagSession.EngineTotalMs / renderFrames;
            long sceneBuildsDelta =
                (_engine?.SceneCacheBuildCount ?? 0)
                - _zoomDiagSession.SceneBuildsAtStart;
            string levelRange =
                _zoomDiagSession.MinTargetLevel == int.MaxValue
                    ? "none"
                    : $"{_zoomDiagSession.MinTargetLevel}..{_zoomDiagSession.MaxTargetLevel}";
            return
                $"session={_zoomDiagPreviewSession} reason={reason} " +
                $"frames={renderFrames} inputs={_zoomDiagSession.Inputs} " +
                $"zoomIn={_zoomDiagSession.ZoomInFrames} " +
                $"zoomOut={_zoomDiagSession.ZoomOutFrames} " +
                $"other={_zoomDiagSession.OtherFrames} " +
                $"scale={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MinScale, "F3")}.." +
                $"{GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxScale, "F3")} " +
                $"levels={levelRange} " +
                $"loaded={_zoomDiagSession.LoadedTiles} " +
                $"unloaded={_zoomDiagSession.UnloadedTiles} " +
                $"compacted={_zoomDiagSession.CompactedTiles} " +
                $"presentSkipped={_zoomDiagSession.PresentSkippedFrames} " +
                $"peakResident={_zoomDiagSession.PeakResidentTiles} " +
                $"peakTextureMiB={GpuInkZoomDiagnostics.Number(_zoomDiagSession.PeakTextureBytes / 1048576.0, "F2")} " +
                $"peakPending={_zoomDiagSession.PeakPendingTiles} " +
                $"hostMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.HostTotalMs)} " +
                $"hostAvg={GpuInkZoomDiagnostics.Number(hostAverage)} " +
                $"hostMax={GpuInkZoomDiagnostics.Number(_zoomDiagSession.HostMaxMs)} " +
                $"maxHostFrame={_zoomDiagSession.MaxHostFrame} " +
                $"maxHostDir={(_zoomDiagSession.MaxHostDirection == string.Empty ? "none" : _zoomDiagSession.MaxHostDirection)} " +
                $"maxHostLevel={_zoomDiagSession.MaxHostLevel} " +
                $"maxHostLoaded={_zoomDiagSession.MaxHostLoaded} " +
                $"maxHostUnloaded={_zoomDiagSession.MaxHostUnloaded} " +
                $"maxHostResident={_zoomDiagSession.MaxHostResidentBefore}->{_zoomDiagSession.MaxHostResidentAfter} " +
                $"maxHostPending={_zoomDiagSession.MaxHostPending} " +
                $"cacheMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.StrokeCacheTotalMs)} " +
                $"maxCacheMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxStrokeCacheMs)} " +
                $"engineMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.EngineTotalMs)} " +
                $"engineAvg={GpuInkZoomDiagnostics.Number(engineAverage)} " +
                $"engineMax={GpuInkZoomDiagnostics.Number(_zoomDiagSession.EngineMaxMs)} " +
                $"prepareMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.PrepareTotalMs)} " +
                $"maxPrepareMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxPrepareMs)} " +
                $"maxPrepareFrame={_zoomDiagSession.MaxPrepareFrame} " +
                $"unloadMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.UnloadTotalMs)} " +
                $"maxUnloadMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxUnloadMs)} " +
                $"requestMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.RequestTotalMs)} " +
                $"maxRequestMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxRequestMs)} " +
                $"maxRequestFrame={_zoomDiagSession.MaxRequestFrame} " +
                $"loadMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.LoadTotalMs)} " +
                $"maxLoadMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxLoadMs)} " +
                $"maxLoadFrame={_zoomDiagSession.MaxLoadFrame} " +
                $"planMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.PlanTotalMs)} " +
                $"maxPlanMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxPlanMs)} " +
                $"maxPlanFrame={_zoomDiagSession.MaxPlanFrame} " +
                $"textureMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.TextureCreateTotalMs)} " +
                $"maxTextureMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxTextureCreateMs)} " +
                $"maxTextureFrame={_zoomDiagSession.MaxTextureFrame} " +
                $"uploadMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.BufferUploadTotalMs)} " +
                $"maxUploadMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxBufferUploadMs)} " +
                $"tileDrawMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.TileDrawTotalMs)} " +
                $"maxTileDrawMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxTileDrawMs)} " +
                $"maxTileDrawFrame={_zoomDiagSession.MaxTileDrawFrame} " +
                $"tileSetupMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.TileSetupTotalMs)} " +
                $"maxTileSetupMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxTileSetupMs)} " +
                $"tileFinalizeMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.TileFinalizeTotalMs)} " +
                $"maxTileFinalizeMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxTileFinalizeMs)} " +
                $"tileCleanupMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.TileCleanupTotalMs)} " +
                $"maxTileCleanupMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxTileCleanupMs)} " +
                $"compositeMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.CompositeTotalMs)} " +
                $"maxCompositeMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxCompositeMs)} " +
                $"maxCompositeFrame={_zoomDiagSession.MaxCompositeFrame} " +
                $"presentMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.PresentTotalMs)} " +
                $"maxPresentMs={GpuInkZoomDiagnostics.Number(_zoomDiagSession.MaxPresentMs)} " +
                $"maxPresentFrame={_zoomDiagSession.MaxPresentFrame} " +
                $"slow12={_zoomDiagSession.Slow12Frames} " +
                $"slow24={_zoomDiagSession.Slow24Frames} " +
                $"sceneBuilds={sceneBuildsDelta}";
        }

        public void SetPreviewTransform(Matrix dipTransform)
        {
            if (_disposed) return;
            ClearDirectCompositionLiveOverlay();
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

            if (_heldDcompTexturePreview)
            {
                if (TryResumeHeldDirectCompositionTexturePreview(dipTransform))
                {
                    TraceZoomDiagTransform("dcomp-texture-resume", dipTransform, started,
                        $"attempt={attempt} base={GpuInkZoomDiagnostics.Matrix(_dcompTexturePreviewBaseMatrix)}",
                        beginSession: !_zoomDiagTransformSessionActive);
                    return;
                }
                SettleHeldPreviewNow();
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

            if (UsingDirectComposition
                && !_selectionPreviewActive && !_selectionPreviewHeld
                && TryUpdateDirectCompositionTexturePreview(dipTransform))
            {
                TraceZoomDiagTransform("dcomp-texture-transform", dipTransform, started,
                    $"attempt={attempt} sceneSegments={_engine.SceneSourceSegmentCount}",
                    beginSession: !_zoomDiagTransformSessionActive);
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
            bool wantsVisualPreview = !UsingDirectComposition
                && (_visualPreviewActive || continueHeld || continueSelection
                    || (!_hasPreviewTransform && CanUseVisualPreview()));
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
                : UsingDirectComposition && !belowBitmapThreshold
                    ? "dcomp-visual-not-ready"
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
                else if (UsingDirectComposition)
                    GpuInkZoomDiagnostics.Trace("host-preview-dcomp-exact", details);
                else
                    GpuInkZoomDiagnostics.Warning("host-preview-exact-fallback", details);
            }
            bool continuingDcompExact = UsingDirectComposition
                && _dcompExactPreviewActive
                && !_fullRedrawNeeded;
            _hasPreviewTransform = true;
            _previewMatrix = dipTransform;
            if (UsingDirectComposition)
            {
                if (continuingDcompExact && belowBitmapThreshold)
                {
                    RawRect nextBounds = ComputeSceneScreenBoundsPx(dipTransform);
                    _dcompExactPreviewDirtyPx = UnionRawRect(
                        _dcompExactPreviewLastBoundsPx,
                        nextBounds);
                    _dcompExactPreviewRegionPending = true;
                    _fullRedrawNeeded = false;
                }
                else
                {
                    _dcompExactPreviewActive = true;
                    _dcompExactPreviewRegionPending = false;
                    _fullRedrawNeeded = true;
                }
            }
            else
            {
                _dcompExactPreviewActive = false;
                _dcompExactPreviewRegionPending = false;
                _fullRedrawNeeded = true;
            }
            QueuePreviewRender(immediateIfIdle: startedExactSession);
            TraceZoomDiagTransform("exact-gpu-transform", dipTransform, started,
                $"reason={fallbackReason} scheduled={_batchDepth == 0} " +
                $"dcompRegion={_dcompExactPreviewRegionPending} " +
                $"dirty=({_dcompExactPreviewDirtyPx.Left},{_dcompExactPreviewDirtyPx.Top}," +
                $"{_dcompExactPreviewDirtyPx.Right},{_dcompExactPreviewDirtyPx.Bottom})",
                beginSession: startedExactSession);
        }

        public void ClearPreviewTransform(bool flushIfNeeded = false)
        {
            if (_disposed) return;
            if (!_hasPreviewTransform) return;
            long started = GpuInkZoomDiagnostics.StartTiming();
            bool wasVisualPreview = _visualPreviewActive;
            bool wasDcompVisualPreview = _dcompVisualPreviewActive;
            bool wasDcompTexturePreview = _dcompTexturePreviewActive;
            bool wasDcompTextureUsesWorld = _dcompTexturePreviewUsesWorld;
            bool wasDcompTextureNeedsSettlement =
                _dcompTexturePreviewNeedsFinalSettlement;
            Rect wasDcompTextureWorldBounds = _dcompTexturePreviewWorldBounds;
            bool wasDcompExactPreview = _dcompExactPreviewActive;
            var previewMatrix = _previewMatrix;
            GpuInkZoomDiagnostics.Trace("host-preview-clear-begin",
                $"flushIfNeeded={flushIfNeeded} visual={wasVisualPreview} " +
                $"dcompVisual={wasDcompVisualPreview} dcompTexture={wasDcompTexturePreview} " +
                $"dcompExact={wasDcompExactPreview} " +
                $"{GpuInkZoomDiagnostics.Matrix(previewMatrix)} {DescribeZoomPreviewState()}");
            if (wasDcompTexturePreview)
                StopDirectCompositionPreviewRefineClock();
            _visualPreviewActive = false;
            _dcompVisualPreviewActive = false;
            _dcompTexturePreviewActive = false;
            _dcompTexturePreviewFramePending = false;
            _dcompTexturePreviewUsesWorld = false;
            _dcompTexturePreviewNeedsFinalSettlement = false;
            _dcompTexturePreviewWorldBounds = Rect.Empty;
            _dcompTexturePreviewBaseMatrix = Matrix.Identity;
            _dcompTexturePreviewResumedFromHeld = false;
            ClearPreviewRenderPending();
            _dcompExactPreviewActive = false;
            _dcompExactPreviewRegionPending = false;
            _dcompExactPreviewDirtyPx = default;
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;

            void TraceClearEnd(string outcome, string extra = null)
            {
                EndZoomDiagTransformSession(outcome);
                GpuInkZoomDiagnostics.Trace("host-preview-clear",
                    $"outcome={outcome} visual={wasVisualPreview} " +
                    $"dcompVisual={wasDcompVisualPreview} dcompTexture={wasDcompTexturePreview} " +
                    $"dcompExact={wasDcompExactPreview} " +
                    $"{GpuInkZoomDiagnostics.Matrix(previewMatrix)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"{(string.IsNullOrEmpty(extra) ? string.Empty : extra + " ")}" +
                    DescribeZoomPreviewState());
            }

            if (wasDcompTexturePreview)
            {
                // Keep the already-presented preview frame on the composition swap chain.
                // Pure pan only skips settlement when the entire scene already fits inside
                // the snapshot viewport; once zoomed in (or with off-screen ink), panning
                // exposes new exterior ink that must settle into the next viewport bitmap.
                bool translationOnly = IsTranslationOnlyMatrix(previewMatrix);
                bool snapshotCoversWholeScene =
                    CanViewportTextureCoverWholeScene(_dcompViewportSnapshotBounds);
                bool exposedOutsideViewport = !ViewportTextureCoversTransform(previewMatrix)
                    && !snapshotCoversWholeScene;
                bool hasOffscreenTiles = !snapshotCoversWholeScene
                    && (_engine.DirectCompositionResidentTileCount > 0
                        || _engine.DirectCompositionPendingTileCount > 0);
                bool needsSettlement = wasDcompTextureUsesWorld
                    || wasDcompTextureNeedsSettlement
                    || !translationOnly
                    || exposedOutsideViewport
                    || hasOffscreenTiles;
                _heldDcompTexturePreview = true;
                _heldDcompPreviewBaseMatrix = previewMatrix;
                _heldDcompPreviewUsesWorld = wasDcompTextureUsesWorld;
                _heldDcompPreviewWorldBounds = wasDcompTextureWorldBounds;
                _heldDcompPreviewNeedsSettlement = needsSettlement;
                _fullRedrawNeeded = true;
                if (!needsSettlement)
                    _engine.ReleaseDirectCompositionPreviewTiles();
                if (_batchDepth == 0 && needsSettlement)
                    ScheduleHeldPreviewSettlement();
                TraceClearEnd(needsSettlement
                    ? "dcomp-texture-held"
                    : "dcomp-texture-held-pan");
                return;
            }

            if (wasDcompVisualPreview)
            {
                bool committed = _dirtyStrokes.Count > 0 || _fullRedrawNeeded
                    || _pendingAppend.Count > 0;
                if (committed)
                {
                    // Keep the transformed composition surface on screen until the exact
                    // redraw is queued, then switch the visual transform back to identity
                    // immediately after Present1 so DWM consumes both in one composition pass.
                    _fullRedrawNeeded = true;
                    WithGpuContext(() =>
                        _engine.SetDirectCompositionTransformAfterNextPresent(
                            Matrix.Identity, _dpiX, _dpiY));
                    if (_batchDepth == 0)
                    {
                        if (flushIfNeeded)
                            FlushNow();
                        else
                            ScheduleFlush();
                    }
                    TraceClearEnd("dcomp-held-until-present", $"committed={committed}");
                    return;
                }

                WithGpuContext(() =>
                    _engine.SetDirectCompositionTransform(
                        Matrix.Identity, _dpiX, _dpiY));
                _dcompSuppressedForWpfPreview = false;
                UpdateDCompViewportBounds();
                TraceClearEnd("dcomp-restored-engine", "committed=False");
                return;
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
            lock (_gpuContextGate)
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
        }

        /// <summary>
        /// Releases the GPU scene buffer, presentation surface and managed stroke cache immediately
        /// when an explicit clear/delete already removed every stroke. Reopening/inking recreates
        /// them lazily on the next flush.
        /// </summary>
        public void ReleaseEmptySurfaceNow()
        {
            lock (_gpuContextGate)
            {
            if (_disposed || _inkCanvas.Strokes?.Count > 0) return;
            InvalidateOrderedPreviewItemCache();
            _idleReleaseTimer?.Stop();
            ClearDirectCompositionLiveOverlay();
            ClearLiveEraserStrokes(presentRestore: false);
            _lineEraseDimmedStrokes.Clear();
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
            _engine.ReleaseIdleSurfaces(
                keepDCompPresenter: IsDirectCompositionPresenterPinned);
            _surfaceResizeNeeded = true;
            _fullRedrawNeeded = true;
            }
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
            if (_heldWorldPreview || _selectionPreviewHeld
                || _heldDcompTexturePreview)
            {
                GpuInkZoomDiagnostics.Trace("host-settle-now",
                    $"heldWorld={_heldWorldPreview} selectionHeld={_selectionPreviewHeld} " +
                    $"heldDcomp={_heldDcompTexturePreview} " +
                    DescribeZoomPreviewState());
                FlushNow();
            }
        }

        private void FlushNow(bool settleHeldPreview)
        {
            if (_disposed) return;
            _previewRenderPending = false;
            if (_heldDcompTexturePreview && !settleHeldPreview)
            {
                // Scheduled preview/render callbacks from the just-finished gesture
                // must not force an early vector refresh during the 650 ms hold window.
                _flushScheduled = false;
                return;
            }
            if (_dcompVisualPreviewActive)
            {
                bool hasNewModelWork = _fullRedrawNeeded || _hasDirtyRect
                    || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0;
                if (!hasNewModelWork)
                {
                    _flushScheduled = false;
                    return;
                }
                _dcompVisualPreviewActive = false;
                _hasPreviewTransform = false;
                _previewMatrix = Matrix.Identity;
                WithGpuContext(() =>
                    _engine.SetDirectCompositionTransformAfterNextPresent(
                        Matrix.Identity, _dpiX, _dpiY));
                _fullRedrawNeeded = true;
            }
            if (_dcompTexturePreviewActive)
            {
                bool hasNewModelWork = _fullRedrawNeeded || _hasDirtyRect
                    || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0;
                if (hasNewModelWork && !_dcompTexturePreviewResumedFromHeld)
                {
                    StopDirectCompositionPreviewRefineClock();
                    _dcompTexturePreviewActive = false;
                    _dcompTexturePreviewFramePending = false;
                    _dcompTexturePreviewUsesWorld = false;
                    _dcompTexturePreviewNeedsFinalSettlement = false;
                    _dcompTexturePreviewWorldBounds = Rect.Empty;
                    _dcompTexturePreviewBaseMatrix = Matrix.Identity;
                    _dcompTexturePreviewResumedFromHeld = false;
                    _hasPreviewTransform = false;
                    _previewMatrix = Matrix.Identity;
                    _fullRedrawNeeded = true;
                }
                else if (_dcompTexturePreviewFramePending)
                {
                    _dcompTexturePreviewFramePending = false;
                    long now = Environment.TickCount64;
                    bool pausedForRefine =
                        now - _lastDcompPreviewTransformTick >= 40;
                    bool exposedOffscreen = !ViewportTextureCoversTransform(_previewMatrix)
                        && !CanViewportTextureCoverWholeScene(_dcompViewportSnapshotBounds);
                    bool activeDragTileReady = !pausedForRefine
                        && exposedOffscreen
                        && _lastDcompTileLoadTick > 0
                        && now - _lastDcompTileLoadTick >= 40;

                    // Avoid redundant full-screen GPU re-composites while waiting for
                    // the 40 ms tile-load cadence when the transform has not changed.
                    if (!pausedForRefine && !activeDragTileReady
                        && _hasLastRenderedDcompPreviewMatrix
                        && _previewMatrix == _lastRenderedDcompPreviewMatrix
                        && _engine.LastDirectCompositionPreviewMetrics.PresentSkipped == 0)
                    {
                        _flushScheduled = false;
                        if (_engine.DirectCompositionPendingTileCount > 0)
                        {
                            _dcompTexturePreviewFramePending = true;
                            QueuePreviewRender(immediateIfIdle: false);
                        }
                        return;
                    }

                    Rect? worldTextureBounds = _dcompTexturePreviewUsesWorld
                        ? _dcompTexturePreviewWorldBounds
                        : null;
                    long previewFrameStarted =
                        GpuInkZoomDiagnostics.StartTiming();
                    long strokeCacheStarted =
                        GpuInkZoomDiagnostics.StartTiming();
                    bool skipTilesForCoveredPan = !_dcompTexturePreviewUsesWorld
                        && IsTranslationOnlyMatrix(_previewMatrix)
                        && CanViewportTextureCoverWholeScene(_dcompViewportSnapshotBounds);
                    var tileItems = skipTilesForCoveredPan
                        ? null
                        : GetCachedOrderedPreviewItemList(_inkCanvas.Strokes);
                    double strokeCacheMs =
                        GpuInkZoomDiagnostics.ElapsedMilliseconds(
                            strokeCacheStarted);
                    int tileLoadBudget = pausedForRefine
                        ? DcompTileRefineLoadBudget
                        : activeDragTileReady
                            ? DcompTileActiveDragLoadBudget
                            : 0;
                    double tileTimeBudgetMs = pausedForRefine
                        ? 8.0
                        : DcompTileActiveDragTimeBudgetMs;
                    if (tileLoadBudget > 0)
                        _lastDcompTileLoadTick = now;
                    long inputCount = Math.Max(
                        0,
                        _zoomDiagTransformAttempts
                        - _zoomDiagLastRenderedTransformAttempts);
                    _zoomDiagLastRenderedTransformAttempts =
                        _zoomDiagTransformAttempts;
                    bool previewRendered = WithGpuContext(() =>
                        _engine.RenderDirectCompositionTexturePreview(
                            _previewMatrix,
                            _dpiX,
                            _dpiY,
                            worldTextureBounds,
                            tileItems,
                            _dcompTexturePreviewModelMatrix,
                            _sceneVersion,
                            tileLoadBudget,
                            tileTimeBudgetMs));
                    NotifyPresentationStateIfChanged();
                    double previewHostMs =
                        GpuInkZoomDiagnostics.ElapsedMilliseconds(
                            previewFrameStarted);
                    if (_zoomDiagTransformSessionActive)
                    {
                        TraceDirectCompositionZoomFrame(
                            inputCount,
                            tileLoadBudget,
                            strokeCacheMs,
                            previewHostMs,
                            _engine.SceneSourceSegmentCount);
                    }
                    if (previewRendered)
                    {
                        if (_engine.LastDirectCompositionPreviewMetrics.PresentSkipped == 0)
                        {
                            _lastRenderedDcompPreviewMatrix = _previewMatrix;
                            _hasLastRenderedDcompPreviewMatrix = true;
                        }
                        _flushScheduled = false;
                        HudDiagnosticsRuntime.NotifyCanvasActivity();
                        if (_dcompTexturePreviewActive
                            && (_engine.DirectCompositionPendingTileCount > 0
                                || _engine.LastDirectCompositionPreviewMetrics
                                    .PresentSkipped > 0))
                        {
                            _dcompTexturePreviewFramePending = true;
                            QueuePreviewRender(immediateIfIdle: false);
                        }
                        return;
                    }
                    StopDirectCompositionPreviewRefineClock();
                    _dcompTexturePreviewActive = false;
                    _dcompTexturePreviewUsesWorld = false;
                    _dcompTexturePreviewNeedsFinalSettlement = false;
                    _dcompTexturePreviewWorldBounds = Rect.Empty;
                    _dcompTexturePreviewBaseMatrix = Matrix.Identity;
                    _dcompTexturePreviewResumedFromHeld = false;
                    _dcompExactPreviewActive = true;
                    _fullRedrawNeeded = true;
                }
                else
                {
                    _flushScheduled = false;
                    return;
                }
            }
            bool settlingDiag = !_visualPreviewActive && settleHeldPreview
                && (_heldWorldPreview || _selectionPreviewHeld
                    || _heldDcompTexturePreview);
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
                    if (_dcompSelectionPreviewActive)
                    {
                        WithGpuContext(() =>
                            _engine.EndDirectCompositionSelectionPreview());
                        _dcompSelectionPreviewActive = false;
                        _dcompSelectionUploadGeneration = -1;
                    }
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
                    if (_dcompSelectionPreviewActive)
                        WithGpuContext(() =>
                            _engine.RequestDirectCompositionSelectionRestoreAfterNextPresent());
                }
                if (_heldWorldPreview)
                {
                    _heldWorldPreview = false;
                    refreshViewportPreview = true;
                    // Keep the held preview on screen while the exact surface is rebuilt.
                    // Clearing it first exposes a blank/stale D3DImage for hundreds of ms.
                }
                if (_heldDcompTexturePreview)
                {
                    ClearHeldDcompPreviewState();
                    _fullRedrawNeeded = true;
                    // The front composition buffer keeps the old bitmap until the exact
                    // PDF/ink raster is ready and Present1 swaps it atomically.
                }
                _hasPreviewTransform = false;
                _previewMatrix = Matrix.Identity;
                _fullRedrawNeeded = true;
            }
            if (_selectionPreviewActive
                || (_visualPreviewActive
                    && (_showingWorldPreview || _showingViewportPreview || _selectionPreviewDisplayed))
                || (!settleHeldPreview && (_heldWorldPreview || _heldDcompTexturePreview
                    || _selectionPreviewHeld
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
            if (_surfaceResizeNeeded)
                UpdateDCompViewportBounds();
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
                if (!WithGpuContext(() => _engine.EnsureSurfaceSize(pxW, pxH)))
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
                    var rebuiltArr = BuildStrokeCacheEntries(dirtyList);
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
                            ApplyLineEraseDimming(stroke, rebuiltArr[i]);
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
                        ApplyLineEraseDimming(stroke, rebuilt);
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
                    WithGpuContext(() =>
                        _engine.RenderFull(items, vt1, vt2, _sceneVersion, isPreview: true));
                }
                else
                {
                    WithGpuContext(() =>
                        _engine.RenderFull(
                            items,
                            new System.Numerics.Vector4((float)_dpiX, (float)_dpiY, 0f, 0f),
                            System.Numerics.Vector4.Zero,
                            _sceneVersion));
                    _dcompViewportSnapshotBounds = GetCachedSceneBounds();
                    _dcompViewportSnapshotSceneVersion = _sceneVersion;
                }
                didFullRedraw = true;
                renderedFrame = true;
                if (UsingDirectComposition && _dcompExactPreviewActive
                    && !_dcompVisualPreviewActive && enginePreviewActive)
                {
                    _dcompExactPreviewLastBoundsPx =
                        ComputeSceneScreenBoundsPx(_previewMatrix);
                    _dcompExactPreviewRegionPending = false;
                    _dcompExactPreviewDirtyPx = default;
                }
            }
            else if (UsingDirectComposition && _dcompExactPreviewActive
                && _dcompExactPreviewRegionPending)
            {
                RawRect dirtyPx = _dcompExactPreviewDirtyPx;
                _dcompExactPreviewDirtyPx = default;
                _dcompExactPreviewRegionPending = false;
                var items = BuildOrderedItemList(strokes);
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
                WithGpuContext(() =>
                    _engine.RenderPreviewRegion(items, dirtyPx, vt1, vt2));
                _dcompExactPreviewLastBoundsPx =
                    ComputeSceneScreenBoundsPx(_previewMatrix);
                renderedFrame = true;
            }
            else if (_hasDirtyRect)
            {
                // Any unrendered tail-appended strokes must be included in the dirty region
                // before clearing _pendingAppend, otherwise they are silently skipped.
                PromotePendingAppendToDirtyRect();
                RawRect dirtyPx = DipRectToPixelRect(_dirtyDipRect, pxW, pxH);
                long dirtyArea = (long)Math.Max(0, dirtyPx.Right - dirtyPx.Left) * Math.Max(0, dirtyPx.Bottom - dirtyPx.Top);
                long fullArea = (long)pxW * pxH;
                var items = BuildOrderedItemList(strokes);
                _hasDirtyRect = false;
                _dirtyDipRect = Rect.Empty;

                if (dirtyArea > fullArea * 6 / 10)
                {
                    WithGpuContext(() =>
                        _engine.RenderFull(
                            items,
                            new System.Numerics.Vector4((float)_dpiX, (float)_dpiY, 0f, 0f),
                            System.Numerics.Vector4.Zero,
                            _sceneVersion));
                    _dcompViewportSnapshotBounds = GetCachedSceneBounds();
                    _dcompViewportSnapshotSceneVersion = _sceneVersion;
                    didFullRedraw = true;
                    renderedFrame = true;
                }
                else if (dirtyArea > 0)
                {
                    WithGpuContext(() =>
                        _engine.RenderDirtyRect(
                            items, dirtyPx, (float)_dpiX, (float)_dpiY));
                    _dcompViewportSnapshotBounds = GetCachedSceneBounds();
                    _dcompViewportSnapshotSceneVersion = _sceneVersion;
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
                WithGpuContext(() =>
                    _engine.RenderIncrementalAppend(
                        appendItems, (float)_dpiX, (float)_dpiY));
                _dcompViewportSnapshotBounds = GetCachedSceneBounds();
                _dcompViewportSnapshotSceneVersion = _sceneVersion;
                renderedFrame = true;
            }

            if (_engine.ConsumeNeedsFullRedraw() && _engine.IsHealthy)
            {
                var recoveryItems = BuildOrderedItemList(strokes);
                WithGpuContext(() =>
                    _engine.RenderFull(
                        recoveryItems,
                        new System.Numerics.Vector4((float)_dpiX, (float)_dpiY, 0f, 0f),
                        System.Numerics.Vector4.Zero,
                        _sceneVersion));
                _dcompViewportSnapshotBounds = GetCachedSceneBounds();
                _dcompViewportSnapshotSceneVersion = _sceneVersion;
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
            if (_dcompSelectionPreviewActive && renderedFrame)
            {
                _dcompSelectionPreviewActive = false;
                _dcompSelectionGpuDirectActive = false;
                _dcompSelectionUploadGeneration = -1;
            }
            if (settlingDiag)
            {
                _lastSettleKeptHeldPreview =
                    heldPreviewVisibleForSwap || settleHeldPreview;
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
            NotifyPresentationStateIfChanged();
        }

        public BitmapSource RenderPreviewBitmap(
            double previewWidth,
            double previewHeight,
            double scale,
            double translationX,
            double translationY)
        {
            lock (_gpuContextGate)
            {
                if (!IsActive) return null;
                int pxW = Math.Max(1, (int)Math.Ceiling(previewWidth));
                int pxH = Math.Max(1, (int)Math.Ceiling(previewHeight));
                var items = BuildOrderedItemList(_inkCanvas.Strokes);
                return _engine.RenderToBitmap(
                    items, pxW, pxH, (float)scale, (float)scale,
                    (float)translationX, (float)translationY);
            }
        }

        internal byte[] ReadBackPixels()
        {
            lock (_gpuContextGate)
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

        private List<(Stroke Stroke, GpuStrokeCacheEntry Entry)>
            GetCachedOrderedPreviewItemList(StrokeCollection strokes)
        {
            if (_orderedPreviewItemCache != null
                && _orderedPreviewItemSceneVersion == _sceneVersion
                && ReferenceEquals(strokes, _subscribedStrokes))
                return _orderedPreviewItemCache;
            var items = BuildOrderedItemList(strokes);
            _orderedPreviewItemCache = items;
            _orderedPreviewItemSceneVersion = _sceneVersion;
            return items;
        }

        private void InvalidateOrderedPreviewItemCache()
        {
            _orderedPreviewItemCache = null;
            _orderedPreviewItemSceneVersion = -1;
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
                var built = BuildStrokeCacheEntries(missing);
                for (int i = 0; i < missing.Count; i++)
                {
                    ApplyLineEraseDimming(missing[i], built[i]);
                    _strokeCache[missing[i]] = built[i];
                    missing[i].Invalidated += OnStrokeInvalidated;
                }
            }
            else
            {
                for (int i = 0; i < missing.Count; i++)
                {
                    var builtEntry = GpuStrokeCacheEntry.Build(missing[i]);
                    ApplyLineEraseDimming(missing[i], builtEntry);
                    _strokeCache[missing[i]] = builtEntry;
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

        /// <summary>
        /// Builds stroke cache entries in parallel for plain <see cref="Stroke"/> instances
        /// while keeping custom <see cref="Stroke"/> subclasses (which may hold unfrozen WPF
        /// DispatcherObjects such as Geometry) on the UI thread.
        /// </summary>
        private static GpuStrokeCacheEntry[] BuildStrokeCacheEntries(IReadOnlyList<Stroke> strokes)
        {
            int count = strokes.Count;
            var entries = new GpuStrokeCacheEntry[count];
            if (count < 64)
            {
                for (int i = 0; i < count; i++)
                    entries[i] = GpuStrokeCacheEntry.Build(strokes[i]);
                return entries;
            }

            var parallelIndices = new List<int>(count);
            for (int i = 0; i < count; i++)
            {
                Stroke s = strokes[i];
                if (s != null && s.GetType() == typeof(Stroke))
                    parallelIndices.Add(i);
                else
                    entries[i] = GpuStrokeCacheEntry.Build(s);
            }

            if (parallelIndices.Count >= 64)
            {
                Parallel.For(0, parallelIndices.Count, idx =>
                {
                    int strokeIndex = parallelIndices[idx];
                    entries[strokeIndex] = GpuStrokeCacheEntry.Build(strokes[strokeIndex]);
                });
            }
            else
            {
                for (int idx = 0; idx < parallelIndices.Count; idx++)
                {
                    int strokeIndex = parallelIndices[idx];
                    entries[strokeIndex] = GpuStrokeCacheEntry.Build(strokes[strokeIndex]);
                }
            }
            return entries;
        }

        private void RebuildCache()
        {
            InvalidateOrderedPreviewItemCache();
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
                var entries = BuildStrokeCacheEntries(arr);

                for (int i = 0; i < count; i++)
                {
                    ApplyLineEraseDimming(arr[i], entries[i]);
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
            if (_heldDcompTexturePreview)
            {
                ClearHeldDcompPreviewState();
                CancelHeldPreviewSettlement();
            }
            CancelSelectionPreview(restoreEngineVisual: false);
            ClearSelectionPreviewData();
            CancelVisualPreview(restoreEngineVisual: false);
            ClearLiveEraserStrokes(presentRestore: false);
            _lineEraseDimmedStrokes.Clear();
            try { _rendererStrokesProp.SetValue(_renderer, _emptyRendererStrokes); } catch { }
            SubscribeStrokes(e.NewStrokes);
            RebuildCache();
            _sceneVersion++;
            ScheduleFlush();
        }

        private void OnStrokesChanged(object sender, StrokeCollectionChangedEventArgs e)
        {
            if (_disposed) return;
            InvalidateOrderedPreviewItemCache();

            int removedCount = e.Removed?.Count ?? 0;
            int addedCount = e.Added?.Count ?? 0;
            if (_heldDcompTexturePreview && (removedCount > 0 || addedCount > 0))
            {
                ClearHeldDcompPreviewState();
                CancelHeldPreviewSettlement();
                _fullRedrawNeeded = true;
            }
            if ((_dcompVisualPreviewActive || _dcompTexturePreviewActive)
                && (removedCount > 0 || addedCount > 0))
            {
                bool holdVisualHandoff = _dcompVisualPreviewActive;
                CancelDirectCompositionPreview(
                    holdTransformUntilNextPresent: holdVisualHandoff);
                _fullRedrawNeeded = true;
            }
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
                        || _dcompVisualPreviewActive
                        || _dcompTexturePreviewActive
                        || _heldDcompTexturePreview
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
                    _lineEraseDimmedStrokes.Remove(s);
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
                    PromotePendingAppendToDirtyRect();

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
                if (isTailAppend)
                {
                    for (int i = 0; i < addedCount; i++)
                    {
                        if (!ReferenceEquals(_inkCanvas.Strokes[total - addedCount + i], e.Added[i]))
                        {
                            isTailAppend = false;
                            break;
                        }
                    }
                }

                if (addedCount >= 64)
                {
                    var arr = new Stroke[addedCount];
                    e.Added.CopyTo(arr, 0);
                    var built = BuildStrokeCacheEntries(arr);
                    for (int i = 0; i < addedCount; i++)
                    {
                        var s = arr[i];
                        var entry = built[i];
                        _strokeCache[s] = entry;
                        s.Invalidated += OnStrokeInvalidated;
                        if (isTailAppend)
                            AddPendingAppend(s);
                        else
                            UnionDirtyDip(entry.DipBounds);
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
                        if (isTailAppend)
                            AddPendingAppend(s);
                        else
                            UnionDirtyDip(entry.DipBounds);
                    }
                }

                if (!isTailAppend)
                    PromotePendingAppendToDirtyRect();
                else if (addedCount <= 4)
                    syncAppendEligible = true;
            }

            bool previewDisplayed = (_heldWorldPreview
                    && (_showingWorldPreview || _showingViewportPreview))
                || (_selectionPreviewHeld && _selectionPreviewDisplayed);
            if (previewDisplayed && !_visualPreviewActive
                && addedCount > 0 && removedCount == 0)
                return;

            bool deferTranslucentHandoff = addedCount > 0
                && HasTranslucentStroke(e.Added);
            if (_batchDepth == 0 && addedCount > 0 && _engine.PixelWidth == 0)
            {
                FlushNow();
            }
            else if (_batchDepth == 0 && removedCount == 0 && syncAppendEligible
                && !deferTranslucentHandoff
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

        private static bool HasTranslucentStroke(StrokeCollection strokes)
        {
            if (strokes == null)
                return false;
            for (int i = 0; i < strokes.Count; i++)
            {
                var attributes = strokes[i]?.DrawingAttributes;
                if (attributes != null
                    && StrokeVisual.ResolveWetInkRenderColor(attributes).A < 255)
                    return true;
            }
            return false;
        }

        private void OnStrokeInvalidated(object sender, EventArgs e)
        {
            if (_disposed || sender is not Stroke stroke) return;
            InvalidateOrderedPreviewItemCache();
            if (!_strokeCache.TryGetValue(stroke, out var entry)) return;
            entry.IsDirty = true;
            _dirtyStrokes.Add(stroke);

            if (_applyingSelectionTransform || _visualPreviewActive
                || _dcompVisualPreviewActive || _dcompTexturePreviewActive)
            {
                _sceneVersion++;
                _sceneBoundsVersion = -1;
                if (!_pendingAppendSet.Contains(stroke))
                    PromotePendingAppendToDirtyRect();
                _fullRedrawNeeded = true;
                _flushScheduled = false;
                return;
            }
            if (_heldDcompTexturePreview)
            {
                ClearHeldDcompPreviewState();
                CancelHeldPreviewSettlement();
                _fullRedrawNeeded = true;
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
                PromotePendingAppendToDirtyRect();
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

            bool gpuDirectDcomp = false;
            BitmapSource baseBitmap = null;
            BitmapSource selectedBitmap = null;
            float preferredScale = (float)Math.Max(_dpiX, _dpiY);
            lock (_gpuContextGate)
            {
                if (UsingDirectComposition && _worldPreviewOverlaySources.Count == 0)
                {
                    int basePxW = 0, basePxH = 0;
                    if (baseItems.Count > 0 && !baseBounds.IsEmpty)
                    {
                        double baseScale = Math.Min(preferredScale,
                            SelectionBasePreviewMaxDimension / Math.Max(baseBounds.Width, baseBounds.Height));
                        basePxW = Math.Clamp((int)Math.Ceiling(baseBounds.Width * baseScale), 1, SelectionBasePreviewMaxDimension);
                        basePxH = Math.Clamp((int)Math.Ceiling(baseBounds.Height * baseScale), 1, SelectionBasePreviewMaxDimension);
                    }
                    double selScale = Math.Min(preferredScale,
                        SelectionPreviewMaxDimension / Math.Max(selectedBounds.Width, selectedBounds.Height));
                    int selPxW = Math.Clamp((int)Math.Ceiling(selectedBounds.Width * selScale), 1, SelectionPreviewMaxDimension);
                    int selPxH = Math.Clamp((int)Math.Ceiling(selectedBounds.Height * selScale), 1, SelectionPreviewMaxDimension);

                    gpuDirectDcomp = _engine.BeginDirectCompositionSelectionPreviewFromItems(
                        baseItems, baseBounds, basePxW, basePxH,
                        selectedItems, selectedBounds, selPxW, selPxH,
                        Matrix.Identity, _dpiX, _dpiY);
                }

                if (!gpuDirectDcomp)
                {
                    _engine.InvalidateSceneCache();
                    if (baseItems.Count > 0 && !baseBounds.IsEmpty)
                    {
                        baseBitmap = _engine.RenderScenePreviewToBitmap(
                            baseItems, baseBounds, SelectionBasePreviewMaxDimension, _sceneVersion,
                            preferredScale);
                        _engine.InvalidateSceneCache();
                        if (baseBitmap == null) return false;
                    }
                    selectedBitmap = _engine.RenderScenePreviewToBitmap(
                        selectedItems, selectedBounds, SelectionPreviewMaxDimension, _sceneVersion,
                        preferredScale);
                    _engine.InvalidateSceneCache();
                    if (selectedBitmap == null)
                    {
                        baseBitmap = null;
                        return false;
                    }
                }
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
            _selectionBaseBounds = (baseBitmap == null && !gpuDirectDcomp) ? Rect.Empty : baseBounds;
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
            _selectionSurfaceGeneration++;
            _dcompSelectionGpuDirectActive = gpuDirectDcomp;
            _dcompSelectionPreviewActive = gpuDirectDcomp;
            _dcompSelectionUploadGeneration = gpuDirectDcomp ? _selectionSurfaceGeneration : -1;
            return true;
        }

        private void RefreshStrokeCacheForPreview()
        {
            if (_dirtyStrokes.Count > 0)
            {
                var dirty = new List<Stroke>(_dirtyStrokes.Count);
                foreach (var stroke in _dirtyStrokes)
                    if (_strokeCache.ContainsKey(stroke)) dirty.Add(stroke);
                var rebuilt = BuildStrokeCacheEntries(dirty);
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
            if (_selectionBaseBitmap == null && _selectionPreviewBitmap == null && !_dcompSelectionGpuDirectActive) return;
            long started = GpuInkZoomDiagnostics.StartTiming();
            bool dcompDrawn = UsingDirectComposition
                && _worldPreviewOverlaySources.Count == 0
                && TryDrawDirectCompositionSelectionPreview();
            if (!dcompDrawn)
            {
                if (UsingDirectComposition)
                {
                    // Fallback to the tested WPF two-layer bitmap path when a transient
                    // DComp surface cannot be created. Hide the overlay to avoid doubles.
                    _dcompSuppressedForWpfPreview = true;
                    lock (_gpuContextGate)
                        _engine.SetDirectCompositionVisible(false);
                    NotifyPresentationStateIfChanged();
                }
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
                _gpuVisualHasDrawing = true;
                _lastDrawnSource = null;
                _lastDrawnWidth = 0;
                _lastDrawnHeight = 0;
            }
            _zoomDiagSelectionDraws++;
            _dcompSelectionFramePending = false;
            _showingWorldPreview = false;
            _showingViewportPreview = false;
            _selectionPreviewDisplayed = true;
            if (GpuInkZoomDiagnostics.ShouldTraceSample(_zoomDiagSelectionDraws, 4, 12))
            {
                GpuInkZoomDiagnostics.Trace("host-selection-draw",
                    $"draw={_zoomDiagSelectionDraws} frame={_zoomDiagSelectionFrames} " +
                    $"path={(dcompDrawn ? "dcomp" : "wpf")} " +
                    $"matrix={GpuInkZoomDiagnostics.Matrix(_selectionPreviewMatrix)} " +
                    $"baseBitmap={GpuInkZoomDiagnostics.Bitmap(_selectionBaseBitmap)} " +
                    $"baseBounds={GpuInkZoomDiagnostics.Rect(_selectionBaseBounds)} " +
                    $"selectedBitmap={GpuInkZoomDiagnostics.Bitmap(_selectionPreviewBitmap)} " +
                    $"selectedBounds={GpuInkZoomDiagnostics.Rect(_selectionPreviewBounds)} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    DescribeZoomPreviewState());
            }
        }

        private bool TryDrawDirectCompositionSelectionPreview()
        {
            lock (_gpuContextGate)
            {
            if (!UsingDirectComposition || (_selectionPreviewBitmap == null && !_dcompSelectionGpuDirectActive))
                return false;

            bool needsUpload = !_dcompSelectionPreviewActive
                || _dcompSelectionUploadGeneration != _selectionSurfaceGeneration;
            bool ok;
            if (needsUpload)
            {
                if (_selectionPreviewBitmap == null)
                    return false;
                ok = _engine.BeginDirectCompositionSelectionPreview(
                    _selectionBaseBitmap,
                    _selectionBaseBounds,
                    _selectionPreviewBitmap,
                    _selectionPreviewBounds,
                    _selectionPreviewMatrix,
                    _dpiX,
                    _dpiY);
                if (ok)
                {
                    _dcompSelectionPreviewActive = true;
                    _dcompSelectionUploadGeneration = _selectionSurfaceGeneration;
                }
            }
            else
            {
                ok = _engine.UpdateDirectCompositionSelectionPreview(
                    _selectionPreviewMatrix,
                    _dpiX,
                    _dpiY);
            }

            if (!ok)
            {
                if (_dcompSelectionPreviewActive)
                    _engine.EndDirectCompositionSelectionPreview();
                _dcompSelectionPreviewActive = false;
                _dcompSelectionUploadGeneration = -1;
                return false;
            }

            ClearGpuVisual();
            _dcompSuppressedForWpfPreview = false;
            UpdateDCompViewportBounds();
            return true;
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
            Rect bounds;
            var items = BuildOrderedItemList(_inkCanvas.Strokes);
            long buildsDelta;
            System.Windows.Media.Imaging.BitmapSource bitmap;
            lock (_gpuContextGate)
            {
                long buildsBefore = _engine.SceneCacheBuildCount;
                bounds = GetCachedSceneBounds();
                // 留一点抗锯齿边距，避免平移/旋转到边缘时裁到半透明像素。
                bounds.Inflate(2, 2);
                GpuInkZoomDiagnostics.Trace("host-world-preview-begin",
                    $"items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(bounds)} " +
                    $"maxDimension={WorldPreviewMaxDimension} sceneVersion={_sceneVersion} " +
                    DescribeZoomPreviewState());
                bitmap = _engine.RenderScenePreviewToBitmap(
                    items, bounds, WorldPreviewMaxDimension, _sceneVersion,
                    (float)Math.Max(_dpiX, _dpiY));
                buildsDelta = _engine.SceneCacheBuildCount - buildsBefore;
            }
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
            System.Windows.Media.Imaging.BitmapSource bitmap;
            lock (_gpuContextGate)
                bitmap = _engine.CaptureOutputBitmap();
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
            StopDirectCompositionPreviewRefineClock();
            string before = DescribeZoomBuffers() + " " + DescribeZoomPreviewState();
            _showingWorldPreview = false;
            _showingViewportPreview = false;
            _heldWorldPreview = false;
            _previewUsesViewportBitmap = false;
            _gpuVisual.Transform = null;
            if (UsingDirectComposition)
            {
                ClearGpuVisual();
                _dcompSuppressedForWpfPreview = false;
                lock (_gpuContextGate)
                    _engine.SetDirectCompositionTransform(Matrix.Identity, _dpiX, _dpiY);
                UpdateDCompViewportBounds();
            }
            else if (_engine.PixelWidth > 0 && _engine.PixelHeight > 0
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

        private bool TryResumeHeldDirectCompositionTexturePreview(Matrix dipTransform)
        {
            if (!_heldDcompTexturePreview
                || !UsingDirectComposition
                || _surfaceResizeNeeded
                || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                || _selectionPreviewActive || _selectionPreviewHeld
                || _dcompSelectionPreviewActive)
                return false;

            Matrix combined = Matrix.Multiply(_heldDcompPreviewBaseMatrix, dipTransform);
            if (!IsFiniteMatrix(combined))
                return false;
            bool snapshotCoversWholeScene = CanViewportTextureCoverWholeScene(_dcompViewportSnapshotBounds);
            if (!_heldDcompPreviewUsesWorld
                && !snapshotCoversWholeScene
                && !ViewportTextureCoversTransform(combined))
                return false;

            CancelHeldPreviewSettlement();
            bool heldUsesWorld = _heldDcompPreviewUsesWorld;
            Rect heldWorldBounds = _heldDcompPreviewWorldBounds;
            Matrix heldBase = _heldDcompPreviewBaseMatrix;
            bool heldNeedsSettlement = _heldDcompPreviewNeedsSettlement;
            ClearHeldDcompPreviewState();
            _visualPreviewActive = false;
            _dcompVisualPreviewActive = false;
            _dcompTexturePreviewActive = true;
            _dcompTexturePreviewFramePending = true;
            _dcompTexturePreviewUsesWorld = heldUsesWorld;
            _dcompTexturePreviewNeedsFinalSettlement =
                heldNeedsSettlement || !IsTranslationOnlyMatrix(dipTransform);
            _dcompTexturePreviewWorldBounds = heldWorldBounds;
            _dcompTexturePreviewBaseMatrix = heldBase;
            _dcompTexturePreviewResumedFromHeld = true;
            _dcompExactPreviewActive = false;
            _dcompExactPreviewRegionPending = false;
            _dcompSuppressedForWpfPreview = false;
            _hasPreviewTransform = true;
            _previewMatrix = Matrix.Multiply(
                _dcompTexturePreviewBaseMatrix, dipTransform);
            UpdateDCompViewportBounds();
            BeginDirectCompositionPreviewRefineSession(dipTransform);
            QueuePreviewRender(immediateIfIdle: !_zoomDiagTransformSessionActive);
            return true;
        }

        private void ClearHeldDcompPreviewState()
        {
            _heldDcompTexturePreview = false;
            _heldDcompPreviewBaseMatrix = Matrix.Identity;
            _heldDcompPreviewUsesWorld = false;
            _heldDcompPreviewWorldBounds = Rect.Empty;
            _heldDcompPreviewNeedsSettlement = false;
        }

        private bool TryUpdateDirectCompositionTexturePreview(Matrix dipTransform)
        {
            if (!UsingDirectComposition)
                return false;

            if (!_dcompTexturePreviewActive)
            {
                if (!ShouldUseBitmapPreview()
                    || _fullRedrawNeeded || _hasDirtyRect || _surfaceResizeNeeded
                    || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0
                    || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                    || !_engine.HasSceneCache
                    || _dcompExactPreviewActive
                    || _selectionPreviewActive || _selectionPreviewHeld
                    || _heldWorldPreview || _showingWorldPreview || _showingViewportPreview
                    || _selectionPreviewDisplayed)
                    return false;

                // DComp gestures use the current viewport bitmap plus on-demand 256px
                // world tiles. A whole-scene low-resolution preview is intentionally not
                // generated: it was both blurry and expensive to resample at 4K.
                bool useWorldTexture = false;
                Rect worldBounds = Rect.Empty;

                CancelHeldPreviewSettlement();
                _visualPreviewActive = false;
                _previewUsesViewportBitmap = false;
                _gpuVisual.Transform = null;
                ClearGpuVisual();
                _dcompVisualPreviewActive = false;
                _dcompTexturePreviewActive = true;
                _dcompTexturePreviewUsesWorld = useWorldTexture;
                _dcompTexturePreviewNeedsFinalSettlement =
                    !IsTranslationOnlyMatrix(dipTransform);
                _dcompTexturePreviewWorldBounds = worldBounds;
                _dcompTexturePreviewBaseMatrix = Matrix.Identity;
                _dcompTexturePreviewResumedFromHeld = false;
                _dcompExactPreviewActive = false;
                _dcompExactPreviewRegionPending = false;
                _dcompSuppressedForWpfPreview = false;
                UpdateDCompViewportBounds();
                BeginDirectCompositionPreviewRefineSession(dipTransform);
            }

            _hasPreviewTransform = true;
            _previewMatrix = Matrix.Multiply(
                _dcompTexturePreviewBaseMatrix, dipTransform);
            _dcompTexturePreviewFramePending = true;
            if (!IsTranslationOnlyMatrix(dipTransform))
                _dcompTexturePreviewNeedsFinalSettlement = true;
            UpdateDirectCompositionPreviewRefineTransform(dipTransform);
            QueuePreviewRender(immediateIfIdle: !_zoomDiagTransformSessionActive);
            return true;
        }

        private static bool IsTranslationOnlyMatrix(Matrix matrix)
        {
            const double epsilon = 1e-4;
            return Math.Abs(matrix.M11 - 1.0) <= epsilon
                && Math.Abs(matrix.M22 - 1.0) <= epsilon
                && Math.Abs(matrix.M12) <= epsilon
                && Math.Abs(matrix.M21) <= epsilon
                && double.IsFinite(matrix.OffsetX)
                && double.IsFinite(matrix.OffsetY);
        }

        private bool ViewportTextureCoversTransform(Matrix dipTransform)
        {
            if (!UsingDirectComposition || _engine == null
                || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                || !(_dpiX > 0) || !(_dpiY > 0)
                || !dipTransform.HasInverse)
                return false;

            Matrix inverse = dipTransform;
            inverse.Invert();
            double width = _engine.PixelWidth / _dpiX;
            double height = _engine.PixelHeight / _dpiY;
            if (!(width > 0) || !(height > 0))
                return false;
            Point p0 = inverse.Transform(new Point(0, 0));
            Point p1 = inverse.Transform(new Point(width, 0));
            Point p2 = inverse.Transform(new Point(width, height));
            Point p3 = inverse.Transform(new Point(0, height));
            double left = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double top = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double right = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double bottom = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            // Small rotations around an arbitrary two-finger pivot move the far screen
            // corners a few DIPs outside the previous viewport raster. Keep resampling that
            // bitmap instead of paying for a whole-scene preview build on frame one, while
            // pure translation keeps a tight tolerance so panning loads off-screen ink promptly.
            double tolerance = IsTranslationOnlyMatrix(dipTransform)
                ? 0.5
                : Math.Clamp(Math.Min(width, height) * 0.012, 0.75, 12.0);
            return left >= -tolerance
                && top >= -tolerance
                && right <= width + tolerance
                && bottom <= height + tolerance;
        }

        private bool CanViewportTextureCoverWholeScene(Rect sceneBounds)
        {
            if (sceneBounds.IsEmpty)
                return true;
            if (_engine == null || !_engine.IsHealthy
                || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                || !double.IsFinite(_dpiX) || _dpiX <= 0
                || !double.IsFinite(_dpiY) || _dpiY <= 0)
                return false;
            sceneBounds.Inflate(2, 2);
            var sourceViewport = new Rect(
                0, 0,
                _engine.PixelWidth / _dpiX,
                _engine.PixelHeight / _dpiY);
            return sourceViewport.Width > 0 && sourceViewport.Height > 0
                && sourceViewport.Contains(sceneBounds);
        }

        private void CancelDirectCompositionPreview(bool holdTransformUntilNextPresent = false)
        {
            bool hadVisual = _dcompVisualPreviewActive;
            bool hadTexture = _dcompTexturePreviewActive;
            if (!hadVisual && !hadTexture)
                return;
            if (hadTexture)
            {
                lock (_gpuContextGate)
                    _engine.ReleaseDirectCompositionPreviewTiles();
                StopDirectCompositionPreviewRefineClock();
            }
            _dcompVisualPreviewActive = false;
            _dcompTexturePreviewActive = false;
            _dcompTexturePreviewFramePending = false;
            _dcompTexturePreviewUsesWorld = false;
            _dcompTexturePreviewNeedsFinalSettlement = false;
            _dcompTexturePreviewWorldBounds = Rect.Empty;
            ClearPreviewRenderPending();
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;
            if (hadTexture)
                _fullRedrawNeeded = true;
            if (hadVisual && UsingDirectComposition)
            {
                if (holdTransformUntilNextPresent)
                {
                    lock (_gpuContextGate)
                        _engine.SetDirectCompositionTransformAfterNextPresent(
                            Matrix.Identity, _dpiX, _dpiY);
                }
                else
                {
                    lock (_gpuContextGate)
                        _engine.SetDirectCompositionTransform(Matrix.Identity, _dpiX, _dpiY);
                }
            }
        }

        private void CancelVisualPreview(bool restoreEngineVisual = true)
        {
            if (!_visualPreviewActive && !_dcompVisualPreviewActive
                && !_dcompTexturePreviewActive && !_heldWorldPreview
                && !_heldDcompTexturePreview && !_dcompExactPreviewActive
                && !_showingWorldPreview && !_showingViewportPreview) return;
            GpuInkZoomDiagnostics.Trace("host-preview-cancel",
                $"restoreEngine={restoreEngineVisual} " +
                DescribeZoomBuffers() + " " + DescribeZoomPreviewState());
            CancelDirectCompositionPreview();
            ClearPreviewRenderPending();
            _dcompExactPreviewActive = false;
            _dcompExactPreviewRegionPending = false;
            _dcompExactPreviewDirtyPx = default;
            _visualPreviewActive = false;
            _heldWorldPreview = false;
            ClearHeldDcompPreviewState();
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

        private void PromotePendingAppendToDirtyRect()
        {
            if (_pendingAppend.Count == 0)
                return;
            for (int i = 0; i < _pendingAppend.Count; i++)
            {
                if (_strokeCache.TryGetValue(_pendingAppend[i], out var entry)
                    && entry != null && !entry.DipBounds.IsEmpty)
                {
                    UnionDirtyDip(entry.DipBounds);
                }
            }
            ClearPendingAppend();
        }

        private void OnInkCanvasSizeChanged(object sender, SizeChangedEventArgs e)
        {
            if (_disposed) return;
            ClearDirectCompositionLiveOverlay();
            if (_heldDcompTexturePreview)
            {
                CancelHeldPreviewSettlement();
                ClearHeldDcompPreviewState();
            }
            InvalidateViewportPreview();
            _surfaceResizeNeeded = true;
            _fullRedrawNeeded = true;
            UpdateDCompViewportBounds();
            ScheduleFlush();
        }

        private void OnInkCanvasIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_disposed) return;
            UpdateDCompViewportBounds();
            if (e.NewValue is not true) return;
            if (_inkCanvas.Strokes?.Count > 0)
            {
                if (_heldDcompTexturePreview)
                {
                    CancelHeldPreviewSettlement();
                    ClearHeldDcompPreviewState();
                }
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
            else if (_engine.PixelWidth > 0 && _engine.PixelHeight > 0)
            {
                UpdateVisualDrawing(_engine.PixelWidth / _dpiX, _engine.PixelHeight / _dpiY, forceRedraw: true);
            }
        }

        private void OnHostWindowViewportChanged(object sender, EventArgs e)
        {
            UpdateDCompViewportBounds();
        }

        private void OnHostWindowDpiChanged(object sender, DpiChangedEventArgs e)
        {
            double oldX = _dpiX, oldY = _dpiY;
            UpdateDpi();
            if (Math.Abs(oldX - _dpiX) > 0.0001 || Math.Abs(oldY - _dpiY) > 0.0001)
            {
                CancelHeldPreviewSettlement();
                ClearHeldDcompPreviewState();
                CancelSelectionPreview(restoreEngineVisual: false);
                ClearSelectionPreviewData();
                CancelVisualPreview(restoreEngineVisual: false);
                InvalidateWorldPreview();
                InvalidateViewportPreview();
                _surfaceResizeNeeded = true;
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
            UpdateDCompViewportBounds();
        }

        private void OnHostWindowVisibilityChanged(
            object sender,
            DependencyPropertyChangedEventArgs e)
        {
            UpdateDCompViewportBounds();
        }

        private void OnInkCanvasLayoutUpdated(object sender, EventArgs e)
        {
            if (!_disposed && _engine?.UsesDirectCompositionLayout == true)
                UpdateDCompViewportBounds();
        }

        private void UpdateDCompViewportBounds()
        {
            if (_disposed || _engine == null || !_engine.UsesDirectCompositionLayout)
                return;
            if (_hostWindow == null || !_hostWindow.IsVisible
                || _hostWindow.WindowState == WindowState.Minimized
                || !_inkCanvas.IsVisible
                || _inkCanvas.ActualWidth <= 0 || _inkCanvas.ActualHeight <= 0)
            {
                WithGpuContext(() => _engine.SetDirectCompositionVisible(false));
                NotifyPresentationStateIfChanged();
                return;
            }

            try
            {
                Point topLeft = _inkCanvas.PointToScreen(new Point(0, 0));
                Point topRight = _inkCanvas.PointToScreen(
                    new Point(_inkCanvas.ActualWidth, 0));
                Point bottomLeft = _inkCanvas.PointToScreen(
                    new Point(0, _inkCanvas.ActualHeight));
                int x = (int)Math.Round(topLeft.X);
                int y = (int)Math.Round(topLeft.Y);
                int width = Math.Max(1, (int)Math.Round(topRight.X - topLeft.X));
                int height = Math.Max(1, (int)Math.Round(bottomLeft.Y - topLeft.Y));
                int clientOffsetX = 0;
                int clientOffsetY = 0;
                if (_hostWindow != null)
                {
                    Point windowOrigin = _hostWindow.PointToScreen(new Point(0, 0));
                    clientOffsetX = (int)Math.Round(topLeft.X - windowOrigin.X);
                    clientOffsetY = (int)Math.Round(topLeft.Y - windowOrigin.Y);
                }
                WithGpuContext(() =>
                    _engine.UpdateDirectCompositionBounds(
                        x, y, width, height, clientOffsetX, clientOffsetY));
                var exclusions = _dcompExclusionProvider?.Invoke();
                if (exclusions == null || exclusions.Count == 0)
                {
                    if (_dcompHadExclusions)
                    {
                        WithGpuContext(() =>
                            _engine.UpdateDirectCompositionExclusions(
                                Array.Empty<RawRect>()));
                        _dcompHadExclusions = false;
                    }
                }
                else
                {
                    var rects = new RawRect[exclusions.Count];
                    for (int i = 0; i < exclusions.Count; i++)
                    {
                        Int32Rect rect = exclusions[i];
                        rects[i] = new RawRect(
                            rect.X,
                            rect.Y,
                            rect.X + rect.Width,
                            rect.Y + rect.Height);
                    }
                    WithGpuContext(() =>
                        _engine.UpdateDirectCompositionExclusions(rects));
                    _dcompHadExclusions = true;
                }
                WithGpuContext(() =>
                    _engine.SetDirectCompositionVisible(
                        !_dcompSuppressedForWpfPreview));
                NotifyPresentationStateIfChanged();
            }
            catch (Exception ex)
            {
                GpuInkZoomDiagnostics.WarningThrottled(
                    "dcomp-bounds-transform-failed",
                    "dcomp-presenter-bounds",
                    $"outcome=hidden exception={ex.GetType().Name}:{ex.Message}",
                    500);
                WithGpuContext(() => _engine.SetDirectCompositionVisible(false));
                NotifyPresentationStateIfChanged();
            }
        }

        private void NotifyPresentationStateIfChanged()
        {
            bool available = UsingDirectComposition
                && !_dcompSuppressedForWpfPreview;
            if (available == _lastPresentationAvailable)
                return;
            _lastPresentationAvailable = available;
            PresentationStateChanged?.Invoke();
        }

        private void OnFrontBufferAvailableChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (_disposed || _engine.UsesDirectCompositionLayout) return;
            if (e.NewValue is true)
            {
                lock (_gpuContextGate)
                    _engine.RebindD3DImageBackBuffer();
                _fullRedrawNeeded = true;
                ScheduleFlush();
            }
            else
            {
                lock (_gpuContextGate)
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

        private static int ClampDoubleToInt(double value, int min, int max)
        {
            if (double.IsNaN(value)) return min;
            if (value <= min) return min;
            if (value >= max) return max;
            return (int)value;
        }

        private RawRect DipRectToPixelRect(Rect dip, int maxW, int maxH)
        {
            if (dip.IsEmpty) return default;
            int left = ClampDoubleToInt(Math.Floor(dip.Left * _dpiX) - 4.0, 0, maxW);
            int top = ClampDoubleToInt(Math.Floor(dip.Top * _dpiY) - 4.0, 0, maxH);
            int right = ClampDoubleToInt(Math.Ceiling(dip.Right * _dpiX) + 4.0, 0, maxW);
            int bottom = ClampDoubleToInt(Math.Ceiling(dip.Bottom * _dpiY) + 4.0, 0, maxH);
            return new RawRect(left, top, right, bottom);
        }

        private RawRect ComputeSceneScreenBoundsPx(Matrix dipTransform)
        {
            Rect bounds = GetCachedSceneBounds();
            int maxW = _engine.PixelWidth;
            int maxH = _engine.PixelHeight;
            if (bounds.IsEmpty || maxW <= 0 || maxH <= 0
                || !IsFiniteMatrix(dipTransform))
                return default;

            Point p0 = dipTransform.Transform(new Point(bounds.Left, bounds.Top));
            Point p1 = dipTransform.Transform(new Point(bounds.Right, bounds.Top));
            Point p2 = dipTransform.Transform(new Point(bounds.Right, bounds.Bottom));
            Point p3 = dipTransform.Transform(new Point(bounds.Left, bounds.Bottom));
            double minX = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double maxX = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double minY = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double maxY = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            int left = ClampDoubleToInt(Math.Floor(minX * _dpiX) - 6.0, 0, maxW);
            int top = ClampDoubleToInt(Math.Floor(minY * _dpiY) - 6.0, 0, maxH);
            int right = ClampDoubleToInt(Math.Ceiling(maxX * _dpiX) + 6.0, 0, maxW);
            int bottom = ClampDoubleToInt(Math.Ceiling(maxY * _dpiY) + 6.0, 0, maxH);
            if (right <= left || bottom <= top)
                return default;
            return new RawRect(left, top, right, bottom);
        }

        private static RawRect UnionRawRect(RawRect a, RawRect b)
        {
            bool aValid = a.Right > a.Left && a.Bottom > a.Top;
            bool bValid = b.Right > b.Left && b.Bottom > b.Top;
            if (!aValid) return bValid ? b : default;
            if (!bValid) return a;
            return new RawRect(
                Math.Min(a.Left, b.Left),
                Math.Min(a.Top, b.Top),
                Math.Max(a.Right, b.Right),
                Math.Max(a.Bottom, b.Bottom));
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
            if (UsingDirectComposition)
            {
                if (_gpuVisualHasDrawing || _dcompSuppressedForWpfPreview || forceRedraw)
                {
                    ClearGpuVisual();
                    _dcompSuppressedForWpfPreview = false;
                    UpdateDCompViewportBounds();
                }
                return;
            }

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
            _gpuVisualHasDrawing = true;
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
            if (_heldDcompTexturePreview && !_heldDcompPreviewNeedsSettlement
                && !_heldWorldPreview && !_selectionPreviewHeld)
                return;
            TimeSpan delay = GetAdaptiveHeldPreviewSettleDelay();
            if (_heldPreviewSettleTimer == null)
            {
                _heldPreviewSettleTimer = new DispatcherTimer(
                    DispatcherPriority.Background, _inkCanvas.Dispatcher)
                {
                    Interval = delay
                };
                _heldPreviewSettleTimer.Tick += OnHeldPreviewSettleTimerTick;
            }
            else
            {
                _heldPreviewSettleTimer.Interval = delay;
            }
            _heldPreviewSettleTimer.Stop();
            _heldPreviewSettleTimer.Start();
            GpuInkZoomDiagnostics.TraceThrottled("host-held-schedule",
                "host-held-schedule",
                $"delayMs={delay.TotalMilliseconds:F0} " +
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
            if (_heldWorldPreview || _selectionPreviewHeld
                || _heldDcompTexturePreview)
            {
                GpuInkZoomDiagnostics.Trace("host-held-timer",
                    $"reason=settle heldWorld={_heldWorldPreview} " +
                    $"selectionHeld={_selectionPreviewHeld} " +
                    $"heldDcomp={_heldDcompTexturePreview} {DescribeZoomPreviewState()}");
                FlushNow();
            }
        }

        private void BeginDirectCompositionPreviewRefineSession(Matrix modelTransform)
        {
            if (_disposed)
                return;
            _dcompTexturePreviewModelMatrix = modelTransform;
            long now = Environment.TickCount64;
            _lastDcompPreviewTransformTick = now;
            _lastDcompTileLoadTick = now;
            _hasLastRenderedDcompPreviewMatrix = false;
        }

        private void UpdateDirectCompositionPreviewRefineTransform(Matrix modelTransform)
        {
            if (_disposed || !_dcompTexturePreviewActive)
                return;
            _dcompTexturePreviewModelMatrix = modelTransform;
            _lastDcompPreviewTransformTick = Environment.TickCount64;
        }

        private void StopDirectCompositionPreviewRefineClock()
        {
            _dcompTexturePreviewModelMatrix = Matrix.Identity;
            _lastDcompPreviewTransformTick = 0;
            _lastDcompTileLoadTick = 0;
            _hasLastRenderedDcompPreviewMatrix = false;
        }

        private void OnIdleReleaseTimerTick(object sender, EventArgs e)
        {
            _idleReleaseTimer?.Stop();
            if (_disposed || _inkCanvas.Strokes?.Count > 0 || _engine.PixelWidth == 0) return;
            ClearGpuVisual();
            lock (_gpuContextGate)
                _engine.ReleaseIdleSurfaces(
                    keepDCompPresenter: IsDirectCompositionPresenterPinned);
            _surfaceResizeNeeded = true;
            _fullRedrawNeeded = true;
        }

        private void ClearGpuVisual()
        {
            if (!_gpuVisualHasDrawing)
                return;
            try
            {
                using (DrawingContext dc = _gpuVisual.RenderOpen()) { }
            }
            catch { }
            _gpuVisualHasDrawing = false;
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

        private void QueuePreviewRender(bool immediateIfIdle)
        {
            _previewRenderPending = true;
            if (_disposed) return;

            if (_batchDepth == 0 && immediateIfIdle)
                ScheduleFlush();
            HookPreviewRendering();
        }

        private void QueueDirectCompositionSelectionRender()
        {
            if (_disposed) return;
            _dcompSelectionFramePending = true;
            HookPreviewRendering();
        }

        private void HookPreviewRendering()
        {
            if (_previewRenderingHooked) return;
            CompositionTarget.Rendering += OnPreviewCompositionRendering;
            _previewRenderingHooked = true;
        }

        private void OnPreviewCompositionRendering(object sender, EventArgs e)
        {
            if (_disposed)
            {
                UnhookPreviewRendering();
                return;
            }
            if (_batchDepth > 0)
                return;

            bool selectionActive = _dcompSelectionFramePending
                && UsingDirectComposition
                && _dcompSelectionPreviewActive
                && (_selectionPreviewBitmap != null || _dcompSelectionGpuDirectActive);
            bool boardActive = _previewRenderPending && _hasPreviewTransform;
            if (!selectionActive && !boardActive)
            {
                _previewRenderPending = false;
                _dcompSelectionFramePending = false;
                UnhookPreviewRendering();
                return;
            }

            if (selectionActive)
            {
                _dcompSelectionFramePending = false;
                DrawSelectionPreview();
            }
            if (boardActive && _previewRenderPending)
            {
                _previewRenderPending = false;
                FlushNow(settleHeldPreview: false);
            }
            if (!_previewRenderPending && !_dcompSelectionFramePending)
                UnhookPreviewRendering();
        }

        private void ClearPreviewRenderPending()
        {
            _previewRenderPending = false;
            if (!_dcompSelectionFramePending)
                UnhookPreviewRendering();
        }

        private void UnhookPreviewRendering()
        {
            if (!_previewRenderingHooked) return;
            _previewRenderingHooked = false;
            CompositionTarget.Rendering -= OnPreviewCompositionRendering;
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
            ClearDirectCompositionLiveOverlay();
            _dcompSelectionFramePending = false;
            ClearPreviewRenderPending();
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
            ClearHeldDcompPreviewState();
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
                _inkCanvas.LayoutUpdated -= OnInkCanvasLayoutUpdated;
            }
            catch { }

            try
            {
                if (_hostWindow != null)
                {
                    _hostWindow.LocationChanged -= OnHostWindowViewportChanged;
                    _hostWindow.SizeChanged -= OnHostWindowViewportChanged;
                    _hostWindow.StateChanged -= OnHostWindowViewportChanged;
                    _hostWindow.DpiChanged -= OnHostWindowDpiChanged;
                    _hostWindow.IsVisibleChanged -= OnHostWindowVisibilityChanged;
                }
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
                    _inkPresenter.ClipToBounds = _savedInkPresenterClipToBounds;
                    _inkPresenter.Opacity = 1;
                    _inkPresenter.InvalidateVisual();
                }
                _inkCanvas?.InvalidateVisual();
            }
            catch { }

            lock (_gpuContextGate)
                _engine?.Dispose();
            if (_lastPresentationAvailable)
            {
                _lastPresentationAvailable = false;
                try { PresentationStateChanged?.Invoke(); } catch { }
            }
        }
    }
}
