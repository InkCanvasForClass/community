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
        private const int VisualPreviewMinimumSegments = 20_000;
        private const int WorldPreviewMaxDimension = 1024;
        private BitmapSource _worldPreviewBitmap;
        private Rect _worldPreviewBounds = Rect.Empty;
        private bool _worldPreviewValid;
        private Matrix _worldPreviewBaseMatrix = Matrix.Identity;
        private bool _showingWorldPreview;
        private bool _deferredWorldPreviewSettlement;
        private DispatcherTimer _worldPreviewSettleTimer;
        private static readonly TimeSpan WorldPreviewSettlementDelay = TimeSpan.FromMilliseconds(650);
        private long _sceneVersion = 1;
        private long _sceneBoundsVersion = -1;
        private Rect _sceneBounds = Rect.Empty;
        private DispatcherTimer _idleReleaseTimer;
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
        internal Transform VisualTransform => _gpuVisual.Transform;
        internal GpuInkD3D11Engine Engine => _engine;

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
                if (_deferredWorldPreviewSettlement)
                    ScheduleWorldPreviewSettlement();
                else if (flushImmediately)
                    FlushNow();
                else
                    ScheduleFlush();
            }
        }

        public void FlushPendingIfNotBatched()
        {
            if (_disposed || _batchDepth != 0 || !HasPendingWork) return;
            if (_deferredWorldPreviewSettlement)
                SettleWorldPreviewNow();
            else
                FlushNow();
        }

        /// <summary>Pre-builds the gesture-time world bitmap after a page restore.</summary>
        public void WarmPreviewCache()
        {
            if (_disposed || _batchDepth > 0) return;
            if (HasPendingWork) FlushNow();
            if (!CanUseVisualPreview()) return;
            EnsureWorldPreviewBitmap();
        }

        public void SetPreviewTransform(Matrix dipTransform)
        {
            if (_disposed) return;
            if (!double.IsFinite(dipTransform.M11) || !double.IsFinite(dipTransform.M12)
                || !double.IsFinite(dipTransform.M21) || !double.IsFinite(dipTransform.M22)
                || !double.IsFinite(dipTransform.OffsetX) || !double.IsFinite(dipTransform.OffsetY)
                || !dipTransform.HasInverse)
                return;

            if (dipTransform.IsIdentity)
            {
                ClearPreviewTransform();
                return;
            }

            // Dense pages can contain hundreds of thousands of tiny segments. Re-rasterizing
            // them for every pan/zoom/rotate frame makes a 40-100 ms frame even on D3D11.
            // Composite a cached whole-scene bitmap during the gesture instead; off-canvas
            // strokes are included because the bitmap covers the complete scene bounds.
            bool continueDeferred = _deferredWorldPreviewSettlement && _worldPreviewValid && _showingWorldPreview;
            if (_visualPreviewActive || continueDeferred || (!_hasPreviewTransform && CanUseVisualPreview()))
            {
                if (!_visualPreviewActive && !continueDeferred && !EnsureWorldPreviewBitmap())
                {
                    // Fall through to the exact GPU transform path when preview allocation fails.
                }
                else
                {
                    _worldPreviewSettleTimer?.Stop();
                    _visualPreviewActive = true;
                    _hasPreviewTransform = true;
                    _previewMatrix = dipTransform;
                    if (!_showingWorldPreview)
                        DrawWorldPreviewBitmap();
                    SetVisualTransform(Matrix.Multiply(_worldPreviewBaseMatrix, dipTransform));
                    return;
                }
            }

            _hasPreviewTransform = true;
            _previewMatrix = dipTransform;
            _fullRedrawNeeded = true;
            if (_batchDepth == 0)
                ScheduleFlush();
        }

        public void ClearPreviewTransform(bool flushIfNeeded = false)
        {
            if (_disposed) return;
            if (!_hasPreviewTransform) return;
            bool wasVisualPreview = _visualPreviewActive;
            var previewMatrix = _previewMatrix;
            _visualPreviewActive = false;
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;
            if (wasVisualPreview)
            {
                bool committed = _dirtyStrokes.Count > 0 || _fullRedrawNeeded || _pendingAppend.Count > 0;
                if (committed)
                    _worldPreviewBaseMatrix = Matrix.Multiply(_worldPreviewBaseMatrix, previewMatrix);
                if (committed && _worldPreviewValid && _showingWorldPreview)
                {
                    _deferredWorldPreviewSettlement = true;
                    SetVisualTransform(_worldPreviewBaseMatrix);
                    if (_batchDepth == 0)
                        ScheduleWorldPreviewSettlement();
                    return;
                }
                if (_deferredWorldPreviewSettlement && _worldPreviewValid && _showingWorldPreview)
                {
                    SetVisualTransform(_worldPreviewBaseMatrix);
                    if (_batchDepth == 0)
                        ScheduleWorldPreviewSettlement();
                    return;
                }
                RestoreEngineVisual();
                if (_batchDepth == 0 && HasPendingWork)
                {
                    if (flushIfNeeded)
                        FlushNow();
                    else
                        ScheduleFlush();
                }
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
        }

        public void NotifyDpiChanged()
        {
            if (_disposed) return;
            double oldX = _dpiX, oldY = _dpiY;
            UpdateDpi();
            if (oldX != _dpiX || oldY != _dpiY)
            {
                CancelVisualPreview();
                InvalidateWorldPreview();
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
            CancelVisualPreview();
            InvalidateWorldPreview();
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

        public void FlushNow()
        {
            if (_disposed) return;
            if (_deferredWorldPreviewSettlement && !_visualPreviewActive && _batchDepth == 0)
            {
                _deferredWorldPreviewSettlement = false;
                _worldPreviewSettleTimer?.Stop();
                RestoreEngineVisual();
            }
            _flushScheduled = false;
            bool enginePreviewActive = _hasPreviewTransform && !_visualPreviewActive;

            if (!_engine.IsHealthy)
            {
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
                DetachRendererFallback();
                return;
            }

            if (renderedFrame)
                HudDiagnosticsRuntime.NotifyCanvasActivity();

            UpdateVisualDrawing(pxW / _dpiX, pxH / _dpiY, forceRedraw: didFullRedraw);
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
            foreach (var stroke in _strokeCache.Keys)
                stroke.Invalidated -= OnStrokeInvalidated;
            _strokeCache.Clear();
            _dirtyStrokes.Clear();
            ClearPendingAppend();
            InvalidateWorldPreview();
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
            CancelVisualPreview();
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
            if (removedCount > 0 || addedCount > 0)
            {
                CancelVisualPreview();
                InvalidateWorldPreview();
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
            if (!_visualPreviewActive)
            {
                if (_deferredWorldPreviewSettlement) CancelVisualPreview();
                InvalidateWorldPreview();
            }
            _sceneVersion++;
            _sceneBoundsVersion = -1;
            if (!_pendingAppendSet.Contains(stroke))
                ClearPendingAppend();
            ScheduleFlush();
        }

        private bool CanUseVisualPreview()
        {
            if (_engine == null || !_engine.IsHealthy || _engine.PixelWidth <= 0 || _engine.PixelHeight <= 0
                || _engine.SceneSourceSegmentCount < VisualPreviewMinimumSegments
                || _fullRedrawNeeded || _hasDirtyRect || _surfaceResizeNeeded
                || _dirtyStrokes.Count > 0 || _pendingAppend.Count > 0
                || _inkCanvas.Strokes == null || _inkCanvas.Strokes.Count == 0)
                return false;
            return !GetCachedSceneBounds().IsEmpty;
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
            if (!CanUseVisualPreview()) return false;
            Rect bounds = GetCachedSceneBounds();
            // 留一点抗锯齿边距，避免平移/旋转到边缘时裁到半透明像素。
            bounds.Inflate(2, 2);
            var items = BuildOrderedItemList(_inkCanvas.Strokes);
            var bitmap = _engine.RenderScenePreviewToBitmap(items, bounds, WorldPreviewMaxDimension, _sceneVersion);
            if (bitmap == null) return false;
            _worldPreviewBitmap = bitmap;
            _worldPreviewBounds = bounds;
            _worldPreviewBaseMatrix = Matrix.Identity;
            _worldPreviewValid = true;
            return true;
        }

        private void InvalidateWorldPreview()
        {
            _worldPreviewBitmap = null;
            _worldPreviewBounds = Rect.Empty;
            _worldPreviewBaseMatrix = Matrix.Identity;
            _worldPreviewValid = false;
        }

        private void DrawWorldPreviewBitmap()
        {
            if (_worldPreviewBitmap == null) return;
            using (DrawingContext dc = _gpuVisual.RenderOpen())
            {
                dc.DrawImage(_worldPreviewBitmap, _worldPreviewBounds);
            }
            _lastDrawnSource = null;
            _lastDrawnWidth = 0;
            _lastDrawnHeight = 0;
            _showingWorldPreview = true;
            _inkPresenter?.InvalidateVisual();
        }

        private void RestoreEngineVisual()
        {
            _showingWorldPreview = false;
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
            _inkPresenter?.InvalidateVisual();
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
            _inkPresenter?.InvalidateVisual();
            _inkCanvas?.InvalidateVisual();
        }

        private void ScheduleWorldPreviewSettlement()
        {
            if (_disposed || _inkCanvas?.Dispatcher == null || !_deferredWorldPreviewSettlement) return;
            if (_worldPreviewSettleTimer == null)
            {
                _worldPreviewSettleTimer = new DispatcherTimer(
                    DispatcherPriority.ApplicationIdle, _inkCanvas.Dispatcher)
                {
                    Interval = WorldPreviewSettlementDelay
                };
                _worldPreviewSettleTimer.Tick += OnWorldPreviewSettleTimerTick;
            }
            _worldPreviewSettleTimer.Stop();
            _worldPreviewSettleTimer.Start();
        }

        private void OnWorldPreviewSettleTimerTick(object sender, EventArgs e)
        {
            _worldPreviewSettleTimer?.Stop();
            if (_disposed || _visualPreviewActive || _batchDepth > 0 || !_deferredWorldPreviewSettlement) return;
            SettleWorldPreviewNow();
        }

        private void SettleWorldPreviewNow()
        {
            if (_disposed || _visualPreviewActive) return;
            _deferredWorldPreviewSettlement = false;
            _worldPreviewSettleTimer?.Stop();
            if (_showingWorldPreview) RestoreEngineVisual();
            if (HasPendingWork) FlushNow();
        }

        private void CancelVisualPreview()
        {
            if (!_visualPreviewActive && !_deferredWorldPreviewSettlement && !_showingWorldPreview) return;
            _visualPreviewActive = false;
            _deferredWorldPreviewSettlement = false;
            _worldPreviewSettleTimer?.Stop();
            _hasPreviewTransform = false;
            _previewMatrix = Matrix.Identity;
            RestoreEngineVisual();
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

            using (DrawingContext dc = _gpuVisual.RenderOpen())
            {
                dc.DrawImage(src, new Rect(0, 0, dipWidth, dipHeight));
            }
            _lastDrawnSource = src;
            _lastDrawnWidth = dipWidth;
            _lastDrawnHeight = dipHeight;
            _inkPresenter?.InvalidateVisual();
            _inkCanvas?.InvalidateVisual();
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
                    FlushNow();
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
            _disposed = true;

            if (_idleReleaseTimer != null)
            {
                _idleReleaseTimer.Stop();
                _idleReleaseTimer.Tick -= OnIdleReleaseTimerTick;
                _idleReleaseTimer = null;
            }
            if (_worldPreviewSettleTimer != null)
            {
                _worldPreviewSettleTimer.Stop();
                _worldPreviewSettleTimer.Tick -= OnWorldPreviewSettleTimerTick;
                _worldPreviewSettleTimer = null;
            }
            _deferredWorldPreviewSettlement = false;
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
