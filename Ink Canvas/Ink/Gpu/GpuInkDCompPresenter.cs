using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using Ink_Canvas.Helpers;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct3D11;
using Vortice.DirectComposition;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DXGI.AlphaMode;
using Usage = Vortice.DXGI.Usage;
using WpfRect = System.Windows.Rect;

namespace Ink_Canvas.Ink.Gpu
{
    /// <summary>
    /// Presents the GPU ink surface through a DirectComposition swap chain directly
    /// on the application HWND. This avoids the D3D11 -> shared texture ->
    /// D3D9Ex -> WPF D3DImage -> DWM path on Windows 8 and newer without creating
    /// a second top-level window that could intercept touch or mouse hit testing.
    /// </summary>
    internal sealed class GpuInkDCompPresenter : IDisposable
    {
        private static long _nextInstanceId;
        private readonly IntPtr _ownerHwnd;
        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly long _instanceId = Interlocked.Increment(ref _nextInstanceId);

        private IDCompositionDevice _compositionDevice;
        private IDCompositionTarget _compositionTarget;
        private IDCompositionVisual _rootVisual;
        private IDCompositionVisual _canvasVisual;
        private IDCompositionVisual _selectionBaseVisual;
        private IDCompositionVisual _selectionSelectedVisual;
        private readonly List<IDCompositionVisual> _canvasTileVisuals = new();
        private readonly List<RawRect> _canvasTileRects = new();
        private readonly List<RawRect> _exclusionScreenRects = new();
        private IDXGISwapChain1 _swapChain;
        private ID3D11Texture2D _backBuffer;
        private IDCompositionSurface _selectionBaseSurface;
        private IDCompositionSurface _selectionSelectedSurface;

        private int _surfaceWidth;
        private int _surfaceHeight;
        private int _boundsX;
        private int _boundsY;
        private int _boundsWidth = 1;
        private int _boundsHeight = 1;
        private bool _boundsApplied;
        private bool _visible;
        private bool _rootAttached;
        private bool _directCanvasContent;
        private bool _presentedAnyFrame;
        private bool _needsFullPresent = true;
        private bool _disposed;
        private bool _selectionPreviewActive;
        private WpfRect _selectionSelectedBounds;
        private int _selectionSelectedPixelWidth;
        private int _selectionSelectedPixelHeight;
        private double _selectionDpiX = 1.0;
        private double _selectionDpiY = 1.0;
        private Matrix3x2 _appliedTransform = Matrix3x2.Identity;
        private long _presentCount;
        private long _skippedPresentCount;
        private long _fullPresentCount;
        private long _dirtyPresentCount;
        private long _surfaceGeneration;
        private long _handoffCount;

        internal bool IsActive =>
            !_disposed && _ownerHwnd != IntPtr.Zero
            && _compositionDevice != null && _compositionTarget != null
            && _rootVisual != null && _canvasVisual != null
            && _swapChain != null && _backBuffer != null;
        internal IntPtr TargetHwnd => _ownerHwnd;
        internal bool IsVisible => _visible && _rootAttached;
        internal int SurfaceWidth => _surfaceWidth;
        internal int SurfaceHeight => _surfaceHeight;
        internal long PresentCount => _presentCount;
        internal long SkippedPresentCount => _skippedPresentCount;
        internal long FullPresentCount => _fullPresentCount;
        internal long DirtyPresentCount => _dirtyPresentCount;
        internal long SurfaceGeneration => _surfaceGeneration;
        internal long HandoffCount => _handoffCount;
        internal long InstanceId => _instanceId;
        internal int CanvasTileCount => _directCanvasContent ? 1 : _canvasTileVisuals.Count;
        internal int ExclusionRectCount => _exclusionScreenRects.Count;
        internal Matrix3x2 AppliedTransform => _appliedTransform;
        internal ID3D11Texture2D BackBuffer => _backBuffer;
        internal string LastFailure { get; private set; }

        private GpuInkDCompPresenter(
            IntPtr ownerHwnd,
            ID3D11Device device,
            ID3D11DeviceContext context,
            int x,
            int y,
            int width,
            int height)
        {
            _ownerHwnd = ownerHwnd;
            _device = device;
            _context = context;
            _boundsX = x;
            _boundsY = y;
            _boundsWidth = Math.Max(1, width);
            _boundsHeight = Math.Max(1, height);
        }

        internal static GpuInkDCompPresenter TryCreate(
            IntPtr ownerHwnd,
            ID3D11Device device,
            ID3D11DeviceContext context,
            int x = 0,
            int y = 0,
            int width = 1,
            int height = 1)
        {
            if (ownerHwnd == IntPtr.Zero || device == null || context == null)
                return null;
            if (Environment.OSVersion.Version < new Version(6, 2))
                return null;

            var presenter = new GpuInkDCompPresenter(
                ownerHwnd, device, context, x, y, width, height);
            try
            {
                if (!presenter.Initialize())
                {
                    presenter.Dispose();
                    return null;
                }
                return presenter;
            }
            catch (Exception ex)
            {
                presenter.LastFailure = ex.Message;
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DirectComposition 呈现器初始化失败: {ex.GetType().Name}: {ex.Message}",
                    LogHelper.LogType.Warning);
                presenter.Dispose();
                return null;
            }
        }

        private bool Initialize()
        {
            using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            DComp.DCompositionCreateDevice(dxgiDevice, out _compositionDevice).CheckError();
            _compositionDevice.CreateTargetForHwnd(_ownerHwnd, true, out _compositionTarget)
                .CheckError();
            _compositionDevice.CreateVisual(out _rootVisual).CheckError();
            _compositionDevice.CreateVisual(out _canvasVisual).CheckError();
            _compositionDevice.CreateVisual(out _selectionBaseVisual).CheckError();
            _compositionDevice.CreateVisual(out _selectionSelectedVisual).CheckError();
            _rootVisual.AddVisual(_canvasVisual, false, null).CheckError();
            _rootVisual.AddVisual(_selectionBaseVisual, true, _canvasVisual).CheckError();
            _rootVisual.AddVisual(_selectionSelectedVisual, true, _selectionBaseVisual).CheckError();
            RebuildCanvasTiles();

            GpuInkZoomDiagnostics.Trace("dcomp-presenter-init",
                $"outcome=ok target=0x{_ownerHwnd.ToInt64():X} instance={_instanceId} " +
                $"bounds=({_boundsX},{_boundsY},{_boundsWidth},{_boundsHeight})");
            return true;
        }

        internal bool EnsureSize(int pixelWidth, int pixelHeight)
        {
            if (_disposed || _compositionDevice == null || _rootVisual == null)
                return false;
            pixelWidth = Math.Max(1, pixelWidth);
            pixelHeight = Math.Max(1, pixelHeight);
            if (_swapChain != null && _backBuffer != null
                && _surfaceWidth == pixelWidth && _surfaceHeight == pixelHeight)
                return true;

            ReleaseSwapChain();
            try
            {
                if (!TryCreateSwapChain(
                        pixelWidth, pixelHeight, "active", out var swapChain, out var backBuffer,
                        out string failure))
                {
                    LastFailure = failure;
                    return false;
                }

                _swapChain = swapChain;
                _backBuffer = backBuffer;
                _surfaceWidth = pixelWidth;
                _surfaceHeight = pixelHeight;
                _surfaceGeneration++;
                _needsFullPresent = true;
                _presentedAnyFrame = _rootAttached;
                if (!_selectionPreviewActive)
                    SetCanvasTileContents(_swapChain);
                _compositionDevice.Commit().CheckError();
                GpuInkZoomDiagnostics.Trace("dcomp-swapchain",
                    $"outcome=created size={pixelWidth}x{pixelHeight} buffers=2 " +
                    $"swapEffect=flip-sequential alpha=premultiplied format=BGRA8 " +
                    $"target=0x{_ownerHwnd.ToInt64():X} instance={_instanceId}");
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                ReleaseSwapChain();
                GpuInkZoomDiagnostics.Warning("dcomp-swapchain",
                    $"outcome=failed size={pixelWidth}x{pixelHeight} " +
                    $"exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        private bool TryCreateSwapChain(
            int pixelWidth,
            int pixelHeight,
            string role,
            out IDXGISwapChain1 swapChain,
            out ID3D11Texture2D backBuffer,
            out string failure)
        {
            swapChain = null;
            backBuffer = null;
            failure = null;
            try
            {
                using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
                using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                using IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>();

                var description = new SwapChainDescription1
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = 2,
                    Scaling = Scaling.Stretch,
                    SwapEffect = SwapEffect.FlipSequential,
                    AlphaMode = AlphaMode.Premultiplied,
                    Flags = SwapChainFlags.None
                };

                swapChain = factory.CreateSwapChainForComposition(_device, description, null);
                if (swapChain == null)
                    throw new InvalidOperationException("CreateSwapChainForComposition returned null");

                backBuffer = swapChain.GetBuffer<ID3D11Texture2D>(0);
                if (backBuffer == null)
                    throw new InvalidOperationException("Swap chain back buffer is unavailable");

                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                backBuffer?.Dispose();
                backBuffer = null;
                swapChain?.Dispose();
                swapChain = null;
                return false;
            }
        }

        internal bool Present(
            ID3D11Texture2D source,
            RawRect dirtyPx,
            bool forceFullFrame,
            Matrix? transformAfterPresent,
            bool restoreSelectionAfterPresent,
            double dpiX,
            double dpiY,
            bool sourceAlreadyInBackBuffer = false,
            bool forceAtomicHandoff = false,
            bool allowPresentSkip = false)
        {
            if (!IsActive || (!sourceAlreadyInBackBuffer && source == null))
                return false;

            dirtyPx = IntersectRect(dirtyPx, new RawRect(0, 0, _surfaceWidth, _surfaceHeight));
            bool full = forceFullFrame || _needsFullPresent
                || dirtyPx.Left == 0 && dirtyPx.Top == 0
                && dirtyPx.Right == _surfaceWidth && dirtyPx.Bottom == _surfaceHeight;
            try
            {
                Matrix3x2 requestedTransform = transformAfterPresent.HasValue
                    ? ToPhysicalMatrix(transformAfterPresent.Value, dpiX, dpiY)
                    : _appliedTransform;
                bool transformHandoff = transformAfterPresent.HasValue
                    && !MatrixNearlyEqual(_appliedTransform, requestedTransform);
                bool selectionHandoff = restoreSelectionAfterPresent && _selectionPreviewActive;
                if (transformHandoff || selectionHandoff || forceAtomicHandoff)
                {
                    return PresentWithAtomicHandoff(
                        source,
                        sourceAlreadyInBackBuffer,
                        transformAfterPresent,
                        restoreSelectionAfterPresent,
                        dpiX,
                        dpiY,
                        selectionHandoff);
                }

                if (!full && (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top))
                    return true;

                var presentParameters = new PresentParameters();
                if (sourceAlreadyInBackBuffer)
                {
                    if (!full)
                    {
                        presentParameters.DirtyRectangles = new[]
                        {
                            new RawRect(dirtyPx.Left, dirtyPx.Top, dirtyPx.Right, dirtyPx.Bottom)
                        };
                    }
                }
                else if (full)
                {
                    _context.CopyResource(_backBuffer, source);
                }
                else
                {
                    var box = new Box(
                        dirtyPx.Left,
                        dirtyPx.Top,
                        0,
                        dirtyPx.Right,
                        dirtyPx.Bottom,
                        1);
                    _context.CopySubresourceRegion(
                        _backBuffer,
                        0,
                        (uint)dirtyPx.Left,
                        (uint)dirtyPx.Top,
                        0,
                        source,
                        0,
                        box);
                    presentParameters.DirtyRectangles = new[]
                    {
                        new RawRect(dirtyPx.Left, dirtyPx.Top, dirtyPx.Right, dirtyPx.Bottom)
                    };
                }

                Result presentResult = _swapChain.Present1(
                    0,
                    allowPresentSkip
                        ? PresentFlags.DoNotWait
                        : PresentFlags.None,
                    presentParameters);
                if (allowPresentSkip
                    && (uint)presentResult.Code
                        == (uint)Vortice.DXGI.ResultCode.WasStillDrawing.Code)
                {
                    _skippedPresentCount++;
                    GpuInkZoomDiagnostics.TraceThrottled(
                        "dcomp-present-skip",
                        "dcomp-present-skip",
                        $"count={_skippedPresentCount} full={full} " +
                        $"size={_surfaceWidth}x{_surfaceHeight}",
                        100);
                    return true;
                }
                if (presentResult.Failure)
                {
                    LastFailure = $"Present1 failed: 0x{presentResult.Code:X8}";
                    GpuInkZoomDiagnostics.Warning("dcomp-present",
                        $"outcome=failed hr=0x{presentResult.Code:X8} full={full} " +
                        $"dirty=({dirtyPx.Left},{dirtyPx.Top},{dirtyPx.Right},{dirtyPx.Bottom})");
                    return false;
                }

                bool visualChanged = false;
                if (restoreSelectionAfterPresent)
                    visualChanged |= RestoreCanvasVisualCore();
                if (transformAfterPresent.HasValue)
                    visualChanged |= SetTransformCore(transformAfterPresent.Value, dpiX, dpiY);
                if (visualChanged)
                    _compositionDevice.Commit().CheckError();

                FinishPresent(full);
                return true;
            }
            catch (SharpGenException ex) when (
                allowPresentSkip
                && (uint)ex.HResult
                    == (uint)Vortice.DXGI.ResultCode.WasStillDrawing.Code)
            {
                _skippedPresentCount++;
                GpuInkZoomDiagnostics.TraceThrottled(
                    "dcomp-present-skip",
                    "dcomp-present-skip",
                    $"count={_skippedPresentCount} size={_surfaceWidth}x{_surfaceHeight}",
                    100);
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-present",
                    $"outcome=exception full={full} exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        private bool PresentWithAtomicHandoff(
            ID3D11Texture2D source,
            bool sourceAlreadyInBackBuffer,
            Matrix? transformAfterPresent,
            bool restoreSelectionAfterPresent,
            double dpiX,
            double dpiY,
            bool selectionWasActive)
        {
            IDXGISwapChain1 stagingChain = null;
            ID3D11Texture2D stagingBuffer = null;
            try
            {
                if (_surfaceWidth <= 0 || _surfaceHeight <= 0)
                    return false;
                if (!TryCreateSwapChain(
                        _surfaceWidth, _surfaceHeight, "handoff",
                        out stagingChain, out stagingBuffer, out string failure))
                {
                    LastFailure = failure;
                    GpuInkZoomDiagnostics.Warning("dcomp-handoff",
                        $"outcome=create-failed size={_surfaceWidth}x{_surfaceHeight} reason={failure}");
                    return false;
                }

                ID3D11Texture2D copySource = sourceAlreadyInBackBuffer ? _backBuffer : source;
                if (copySource == null)
                    throw new InvalidOperationException("Atomic DComp handoff has no source frame.");

                _context.CopyResource(stagingBuffer, copySource);
                Result presentResult = stagingChain.Present1(
                    0,
                    PresentFlags.None,
                    new PresentParameters());
                if (presentResult.Failure)
                {
                    LastFailure = $"Handoff Present1 failed: 0x{presentResult.Code:X8}";
                    GpuInkZoomDiagnostics.Warning("dcomp-handoff",
                        $"outcome=present-failed hr=0x{presentResult.Code:X8} " +
                        $"size={_surfaceWidth}x{_surfaceHeight}");
                    stagingBuffer.Dispose();
                    stagingChain.Dispose();
                    return false;
                }

                IDXGISwapChain1 retiredChain = _swapChain;
                ID3D11Texture2D retiredBuffer = _backBuffer;

                // Swap the exact frame and reset the gesture transform in one composition
                // transaction. The old transformed surface is never displayed with identity,
                // which is what caused the pre-roam frame to flash after releasing a gesture.
                RebuildCanvasTiles(commit: false, forceWhileSelectionPreview: selectionWasActive);
                SetCanvasTileContents(stagingChain);
                if (transformAfterPresent.HasValue)
                    SetTransformCore(transformAfterPresent.Value, dpiX, dpiY);
                if (restoreSelectionAfterPresent || selectionWasActive)
                {
                    _selectionBaseVisual?.SetContent(null);
                    _selectionSelectedVisual?.SetContent(null);
                }
                _compositionDevice.Commit().CheckError();

                _swapChain = stagingChain;
                _backBuffer = stagingBuffer;
                stagingChain = null;
                stagingBuffer = null;
                _surfaceGeneration++;
                _handoffCount++;

                if (restoreSelectionAfterPresent || selectionWasActive)
                {
                    _selectionPreviewActive = false;
                    DisposeSelectionSurfaces();
                }

                retiredBuffer?.Dispose();
                retiredChain?.Dispose();

                FinishPresent(full: true);
                GpuInkZoomDiagnostics.Trace("dcomp-handoff",
                    $"outcome=ok selection={selectionWasActive} transform={transformAfterPresent.HasValue} " +
                    $"size={_surfaceWidth}x{_surfaceHeight} generation={_surfaceGeneration}");
                return true;
            }
            catch (Exception ex)
            {
                stagingBuffer?.Dispose();
                stagingChain?.Dispose();
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-handoff",
                    $"outcome=exception selection={selectionWasActive} " +
                    $"exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        private void FinishPresent(bool full)
        {
            _presentCount++;
            if (full) _fullPresentCount++;
            else _dirtyPresentCount++;
            _needsFullPresent = false;
            _presentedAnyFrame = true;

            if (_visible && !_rootAttached)
            {
                AttachRootCore();
                _compositionDevice.Commit().CheckError();
            }
        }

        internal bool SetTransform(Matrix dipTransform, double dpiX, double dpiY)
        {
            if (_disposed || _compositionDevice == null || _rootVisual == null)
                return false;
            try
            {
                if (SetTransformCore(dipTransform, dpiX, dpiY))
                    _compositionDevice.Commit().CheckError();
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-transform",
                    $"outcome=failed exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        private bool SetTransformCore(Matrix dipTransform, double dpiX, double dpiY)
        {
            Matrix3x2 physical = ToPhysicalMatrix(dipTransform, dpiX, dpiY);
            if (MatrixNearlyEqual(_appliedTransform, physical))
                return false;
            _rootVisual.SetTransform(physical).CheckError();
            _appliedTransform = physical;
            GpuInkZoomDiagnostics.TraceThrottled(
                "dcomp-transform",
                "dcomp-transform",
                $"outcome=committed dip={GpuInkZoomDiagnostics.Matrix(dipTransform)} " +
                $"physical=[{physical.M11:F5},{physical.M12:F5},{physical.M21:F5},{physical.M22:F5}," +
                $"tx={physical.M31:F2},ty={physical.M32:F2}] dpi={dpiX:F2}x{dpiY:F2}",
                120);
            return true;
        }

        internal bool BeginSelectionPreview(
            byte[] basePixels,
            int basePixelWidth,
            int basePixelHeight,
            WpfRect baseBounds,
            byte[] selectedPixels,
            int selectedPixelWidth,
            int selectedPixelHeight,
            WpfRect selectedBounds,
            Matrix selectionTransform,
            double dpiX,
            double dpiY)
        {
            if (_disposed || !IsActive || selectedPixels == null
                || selectedPixelWidth <= 0 || selectedPixelHeight <= 0
                || selectedBounds.IsEmpty || selectedBounds.Width <= 0 || selectedBounds.Height <= 0)
                return false;

            IDCompositionSurface baseSurface = null;
            IDCompositionSurface selectedSurface = null;
            try
            {
                if (basePixels != null && basePixelWidth > 0 && basePixelHeight > 0
                    && !baseBounds.IsEmpty && baseBounds.Width > 0 && baseBounds.Height > 0)
                {
                    baseSurface = CreateSelectionSurface(
                        basePixels, basePixelWidth, basePixelHeight);
                }
                selectedSurface = CreateSelectionSurface(
                    selectedPixels, selectedPixelWidth, selectedPixelHeight);

                _selectionBaseVisual.SetContent(baseSurface);
                _selectionSelectedVisual.SetContent(selectedSurface);
                if (baseSurface != null)
                {
                    Matrix3x2 baseTransform = BuildSelectionTransform(
                        baseBounds,
                        basePixelWidth,
                        basePixelHeight,
                        Matrix.Identity,
                        dpiX,
                        dpiY);
                    _selectionBaseVisual.SetTransform(baseTransform).CheckError();
                }
                else
                {
                    _selectionBaseVisual.SetTransform(Matrix3x2.Identity).CheckError();
                }

                _selectionSelectedBounds = selectedBounds;
                _selectionSelectedPixelWidth = selectedPixelWidth;
                _selectionSelectedPixelHeight = selectedPixelHeight;
                _selectionDpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
                _selectionDpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
                Matrix3x2 selectedTransform = BuildSelectionTransform(
                    selectedBounds,
                    selectedPixelWidth,
                    selectedPixelHeight,
                    selectionTransform,
                    _selectionDpiX,
                    _selectionDpiY);
                _selectionSelectedVisual.SetTransform(selectedTransform).CheckError();

                SetCanvasTileContents(null);
                _selectionBaseSurface?.Dispose();
                _selectionBaseSurface = baseSurface;
                _selectionSelectedSurface?.Dispose();
                _selectionSelectedSurface = selectedSurface;
                baseSurface = null;
                selectedSurface = null;
                _selectionPreviewActive = true;
                _rootVisual.SetTransform(Matrix3x2.Identity).CheckError();
                _appliedTransform = Matrix3x2.Identity;
                _compositionDevice.Commit().CheckError();
                return true;
            }
            catch (Exception ex)
            {
                baseSurface?.Dispose();
                selectedSurface?.Dispose();
                try
                {
                    _selectionBaseVisual?.SetContent(null);
                    _selectionSelectedVisual?.SetContent(null);
                    DisposeSelectionSurfaces();
                    _selectionPreviewActive = false;
                    RebuildCanvasTiles();
                    if (_swapChain != null)
                        SetCanvasTileContents(_swapChain);
                    _compositionDevice?.Commit();
                }
                catch { }
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-selection",
                    $"outcome=begin-failed exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        internal bool UpdateSelectionPreviewTransform(
            Matrix selectionTransform,
            double dpiX,
            double dpiY)
        {
            if (_disposed || !_selectionPreviewActive || _selectionSelectedVisual == null)
                return false;
            try
            {
                _selectionDpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
                _selectionDpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
                Matrix3x2 transform = BuildSelectionTransform(
                    _selectionSelectedBounds,
                    _selectionSelectedPixelWidth,
                    _selectionSelectedPixelHeight,
                    selectionTransform,
                    _selectionDpiX,
                    _selectionDpiY);
                _selectionSelectedVisual.SetTransform(transform).CheckError();
                _compositionDevice.Commit().CheckError();
                GpuInkZoomDiagnostics.TraceThrottled(
                    "dcomp-selection-transform",
                    "dcomp-selection-transform",
                    $"matrix={GpuInkZoomDiagnostics.Matrix(selectionTransform)} " +
                    $"physical=[{transform.M11:F5},{transform.M12:F5},{transform.M21:F5}," +
                    $"{transform.M22:F5},tx={transform.M31:F2},ty={transform.M32:F2}]",
                    120);
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-selection",
                    $"outcome=transform-failed exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        internal void EndSelectionPreview()
        {
            if (_disposed || _compositionDevice == null)
                return;
            try
            {
                if (RestoreCanvasVisualCore())
                    _compositionDevice.Commit().CheckError();
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-selection",
                    $"outcome=end-failed exception={ex.GetType().Name}:{ex.Message}");
            }
        }

        private bool RestoreCanvasVisualCore()
        {
            if (!_selectionPreviewActive && _canvasVisual != null
                && _swapChain != null)
            {
                return false;
            }

            _selectionBaseVisual?.SetContent(null);
            _selectionSelectedVisual?.SetContent(null);
            _selectionPreviewActive = false;
            DisposeSelectionSurfaces();
            RebuildCanvasTiles();
            SetCanvasTileContents(_swapChain);
            return true;
        }

        private void DisposeSelectionSurfaces()
        {
            _selectionBaseSurface?.Dispose();
            _selectionBaseSurface = null;
            _selectionSelectedSurface?.Dispose();
            _selectionSelectedSurface = null;
        }

        private IDCompositionSurface CreateSelectionSurface(
            byte[] pixels,
            int pixelWidth,
            int pixelHeight)
        {
            int expectedLength = checked(pixelWidth * pixelHeight * 4);
            if (pixels.Length < expectedLength)
                throw new ArgumentException("Selection bitmap pixel buffer is too small.", nameof(pixels));

            _compositionDevice.CreateSurface(
                (uint)pixelWidth,
                (uint)pixelHeight,
                Format.B8G8R8A8_UNorm,
                AlphaMode.Premultiplied,
                out IDCompositionSurface surface).CheckError();

            ID3D11Texture2D upload = null;
            IDXGISurface drawSurface = null;
            try
            {
                uint rowPitch = (uint)(pixelWidth * 4);
                upload = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.None
                });
                _context.UpdateSubresource(
                    pixels.AsSpan(0, expectedLength),
                    upload,
                    0,
                    rowPitch,
                    rowPitch * (uint)pixelHeight,
                    null);

                drawSurface = surface.BeginDraw<IDXGISurface>(
                    (RawRect?)null,
                    out Int2 offset);
                using ID3D11Texture2D surfaceTexture =
                    drawSurface.QueryInterface<ID3D11Texture2D>();
                var box = new Box(0, 0, 0, pixelWidth, pixelHeight, 1);
                _context.CopySubresourceRegion(
                    surfaceTexture,
                    0,
                    (uint)Math.Max(0, offset.X),
                    (uint)Math.Max(0, offset.Y),
                    0,
                    upload,
                    0,
                    box);
                _context.Flush();
                surface.EndDraw().CheckError();
                drawSurface.Dispose();
                drawSurface = null;
                upload.Dispose();
                upload = null;
                return surface;
            }
            catch
            {
                if (drawSurface != null)
                {
                    try { surface.EndDraw(); } catch { }
                    drawSurface.Dispose();
                }
                upload?.Dispose();
                surface.Dispose();
                throw;
            }
        }

        private static Matrix3x2 BuildSelectionTransform(
            WpfRect bounds,
            int pixelWidth,
            int pixelHeight,
            Matrix dipTransform,
            double dpiX,
            double dpiY)
        {
            dpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            dpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            double scaleX = bounds.Width / Math.Max(1, pixelWidth);
            double scaleY = bounds.Height / Math.Max(1, pixelHeight);
            Point origin = dipTransform.Transform(new Point(bounds.Left, bounds.Top));
            double m11 = dipTransform.M11 * scaleX * dpiX;
            double m12 = dipTransform.M12 * scaleX * dpiY;
            double m21 = dipTransform.M21 * scaleY * dpiX;
            double m22 = dipTransform.M22 * scaleY * dpiY;
            double m31 = origin.X * dpiX;
            double m32 = origin.Y * dpiY;
            if (!double.IsFinite(m11) || !double.IsFinite(m12)
                || !double.IsFinite(m21) || !double.IsFinite(m22)
                || !double.IsFinite(m31) || !double.IsFinite(m32))
                throw new ArgumentException("Selection composition transform is not finite.");
            return new Matrix3x2(
                (float)m11,
                (float)m12,
                (float)m21,
                (float)m22,
                (float)m31,
                (float)m32);
        }

        internal void SetBounds(int x, int y, int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (x == _boundsX && y == _boundsY
                && width == _boundsWidth && height == _boundsHeight
                && _boundsApplied)
                return;

            _boundsX = x;
            _boundsY = y;
            _boundsWidth = width;
            _boundsHeight = height;
            _boundsApplied = true;
            RebuildCanvasTiles();
            GpuInkZoomDiagnostics.TraceThrottled(
                "dcomp-bounds",
                "dcomp-presenter-bounds",
                $"bounds=({x},{y},{width},{height}) target=0x{_ownerHwnd.ToInt64():X}",
                250);
        }

        internal void SetExclusionRects(IReadOnlyList<RawRect> screenRects)
        {
            int count = screenRects?.Count ?? 0;
            bool same = count == _exclusionScreenRects.Count;
            if (same)
            {
                for (int i = 0; i < count; i++)
                {
                    RawRect a = screenRects[i];
                    RawRect b = _exclusionScreenRects[i];
                    if (a.Left != b.Left || a.Top != b.Top
                        || a.Right != b.Right || a.Bottom != b.Bottom)
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (same)
                return;

            _exclusionScreenRects.Clear();
            if (screenRects != null)
            {
                for (int i = 0; i < count; i++)
                    _exclusionScreenRects.Add(screenRects[i]);
            }
            RebuildCanvasTiles();
        }

        private void RebuildCanvasTiles(bool commit = true, bool forceWhileSelectionPreview = false)
        {
            if (_compositionDevice == null || _canvasVisual == null)
                return;
            if (_selectionPreviewActive && !forceWhileSelectionPreview)
                return;

            if (_exclusionScreenRects.Count == 0)
            {
                if (_directCanvasContent && _canvasTileVisuals.Count == 0
                    && _canvasTileRects.Count == 0)
                    return;

                _canvasVisual.RemoveAllVisuals().CheckError();
                _canvasVisual.SetContent(_selectionPreviewActive ? null : _swapChain).CheckError();
                for (int i = 0; i < _canvasTileVisuals.Count; i++)
                {
                    _canvasTileVisuals[i].SetContent(null);
                    _canvasTileVisuals[i].Dispose();
                }
                _canvasTileVisuals.Clear();
                _canvasTileRects.Clear();
                _directCanvasContent = true;
                if (commit)
                    _compositionDevice.Commit().CheckError();
                GpuInkZoomDiagnostics.TraceThrottled(
                    "dcomp-tiles",
                    "dcomp-presenter-tiles",
                    $"tiles=1 exclusions=0 direct=True bounds={_boundsWidth}x{_boundsHeight}",
                    250);
                return;
            }

            if (_directCanvasContent)
            {
                _canvasVisual.SetContent(null);
                _directCanvasContent = false;
            }

            var nextRects = BuildCanvasTileRects();
            bool same = nextRects.Count == _canvasTileRects.Count;
            if (same)
            {
                for (int i = 0; i < nextRects.Count; i++)
                {
                    RawRect a = nextRects[i];
                    RawRect b = _canvasTileRects[i];
                    if (a.Left != b.Left || a.Top != b.Top
                        || a.Right != b.Right || a.Bottom != b.Bottom)
                    {
                        same = false;
                        break;
                    }
                }
            }
            if (same && _canvasTileVisuals.Count == nextRects.Count)
                return;

            while (_canvasTileVisuals.Count < nextRects.Count)
            {
                _compositionDevice.CreateVisual(out IDCompositionVisual tile).CheckError();
                _canvasTileVisuals.Add(tile);
            }
            while (_canvasTileVisuals.Count > nextRects.Count)
            {
                int last = _canvasTileVisuals.Count - 1;
                IDCompositionVisual stale = _canvasTileVisuals[last];
                _canvasTileVisuals.RemoveAt(last);
                stale.SetContent(null);
                stale.Dispose();
            }

            _canvasVisual.RemoveAllVisuals().CheckError();
            _canvasTileRects.Clear();
            IDCompositionVisual previous = null;
            for (int i = 0; i < nextRects.Count; i++)
            {
                RawRect rect = nextRects[i];
                IDCompositionVisual tile = _canvasTileVisuals[i];
                tile.SetContent(_selectionPreviewActive ? null : _swapChain);
                tile.SetTransform(Matrix3x2.Identity).CheckError();
                tile.SetOffsetX(0f).CheckError();
                tile.SetOffsetY(0f).CheckError();
                tile.SetClip(new RawRectF(
                    rect.Left,
                    rect.Top,
                    rect.Right,
                    rect.Bottom)).CheckError();
                _canvasVisual.AddVisual(tile, true, previous).CheckError();
                previous = tile;
                _canvasTileRects.Add(rect);
            }
            if (commit)
                _compositionDevice.Commit().CheckError();
            GpuInkZoomDiagnostics.TraceThrottled(
                "dcomp-tiles",
                "dcomp-presenter-tiles",
                $"tiles={nextRects.Count} exclusions={_exclusionScreenRects.Count} " +
                $"bounds={_boundsWidth}x{_boundsHeight}",
                250);
        }

        private List<RawRect> BuildCanvasTileRects()
        {
            var rects = new List<RawRect>
            {
                new RawRect(0, 0, _boundsWidth, _boundsHeight)
            };
            for (int i = 0; i < _exclusionScreenRects.Count && rects.Count > 0; i++)
            {
                RawRect screen = _exclusionScreenRects[i];
                int left = Math.Clamp(screen.Left - _boundsX, 0, _boundsWidth);
                int top = Math.Clamp(screen.Top - _boundsY, 0, _boundsHeight);
                int right = Math.Clamp(screen.Right - _boundsX, 0, _boundsWidth);
                int bottom = Math.Clamp(screen.Bottom - _boundsY, 0, _boundsHeight);
                if (right <= left || bottom <= top)
                    continue;

                var next = new List<RawRect>(rects.Count + 4);
                foreach (RawRect rect in rects)
                {
                    int cutLeft = Math.Max(rect.Left, left);
                    int cutTop = Math.Max(rect.Top, top);
                    int cutRight = Math.Min(rect.Right, right);
                    int cutBottom = Math.Min(rect.Bottom, bottom);
                    if (cutRight <= cutLeft || cutBottom <= cutTop)
                    {
                        next.Add(rect);
                        continue;
                    }

                    AddTileRect(next, rect.Left, rect.Top, rect.Right, cutTop);
                    AddTileRect(next, rect.Left, cutBottom, rect.Right, rect.Bottom);
                    AddTileRect(next, rect.Left, cutTop, cutLeft, cutBottom);
                    AddTileRect(next, cutRight, cutTop, rect.Right, cutBottom);
                }
                rects = next;
            }
            return rects;
        }

        private static void AddTileRect(
            ICollection<RawRect> target,
            int left,
            int top,
            int right,
            int bottom)
        {
            if (right > left && bottom > top)
                target.Add(new RawRect(left, top, right, bottom));
        }

        private void SetCanvasTileContents(IUnknown content)
        {
            if (_directCanvasContent)
            {
                _canvasVisual?.SetContent(content);
                return;
            }
            for (int i = 0; i < _canvasTileVisuals.Count; i++)
                _canvasTileVisuals[i].SetContent(content);
        }

        internal void SetVisible(bool visible)
        {
            if (_disposed)
                return;
            _visible = visible;
            if (_compositionDevice == null || _compositionTarget == null || _rootVisual == null)
                return;
            try
            {
                bool changed = false;
                if (visible)
                {
                    if (_presentedAnyFrame && !_rootAttached)
                    {
                        AttachRootCore();
                        changed = true;
                    }
                }
                else if (_rootAttached)
                {
                    DetachRootCore();
                    changed = true;
                }
                if (changed)
                    _compositionDevice.Commit().CheckError();
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-visible",
                    $"outcome=failed visible={visible} exception={ex.GetType().Name}:{ex.Message}");
            }
        }

        private void AttachRootCore()
        {
            if (_rootAttached || _compositionTarget == null || _rootVisual == null)
                return;
            _compositionTarget.SetRoot(_rootVisual).CheckError();
            _rootAttached = true;
        }

        private void DetachRootCore()
        {
            if (!_rootAttached || _compositionTarget == null)
                return;
            _compositionTarget.SetRoot(null).CheckError();
            _rootAttached = false;
        }

        private static Matrix3x2 ToPhysicalMatrix(Matrix dipTransform, double dpiX, double dpiY)
        {
            dpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            dpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            double m11 = dipTransform.M11;
            double m12 = dipTransform.M12 * dpiY / dpiX;
            double m21 = dipTransform.M21 * dpiX / dpiY;
            double m22 = dipTransform.M22;
            double m31 = dipTransform.OffsetX * dpiX;
            double m32 = dipTransform.OffsetY * dpiY;
            if (!double.IsFinite(m11) || !double.IsFinite(m12)
                || !double.IsFinite(m21) || !double.IsFinite(m22)
                || !double.IsFinite(m31) || !double.IsFinite(m32))
                throw new ArgumentException("DirectComposition transform is not finite.", nameof(dipTransform));

            var matrix = new Matrix3x2(
                (float)m11, (float)m12,
                (float)m21, (float)m22,
                (float)m31, (float)m32);
            if (!matrix.IsIdentity
                && Math.Abs(matrix.GetDeterminant()) < 1e-8f)
                throw new ArgumentException("DirectComposition transform is singular.", nameof(dipTransform));
            return matrix;
        }

        private static bool MatrixNearlyEqual(Matrix3x2 a, Matrix3x2 b)
        {
            const float epsilon = 1e-5f;
            return Math.Abs(a.M11 - b.M11) <= epsilon
                && Math.Abs(a.M12 - b.M12) <= epsilon
                && Math.Abs(a.M21 - b.M21) <= epsilon
                && Math.Abs(a.M22 - b.M22) <= epsilon
                && Math.Abs(a.M31 - b.M31) <= 0.01f
                && Math.Abs(a.M32 - b.M32) <= 0.01f;
        }

        private static RawRect IntersectRect(RawRect a, RawRect b) => new(
            Math.Max(a.Left, b.Left),
            Math.Max(a.Top, b.Top),
            Math.Min(a.Right, b.Right),
            Math.Min(a.Bottom, b.Bottom));

        private void ReleaseSwapChain()
        {
            SetCanvasTileContents(null);
            try { _selectionBaseVisual?.SetContent(null); } catch { }
            try { _selectionSelectedVisual?.SetContent(null); } catch { }
            _selectionPreviewActive = false;
            DisposeSelectionSurfaces();
            _backBuffer?.Dispose();
            _backBuffer = null;
            _swapChain?.Dispose();
            _swapChain = null;
            _surfaceWidth = 0;
            _surfaceHeight = 0;
            _needsFullPresent = true;
            _presentedAnyFrame = false;
            _appliedTransform = Matrix3x2.Identity;
            try { _rootVisual?.SetTransform(Matrix3x2.Identity); } catch { }
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            ReleaseSwapChain();
            try { DetachRootCore(); } catch { }
            try { _compositionDevice?.Commit(); } catch { }

            _selectionSelectedVisual?.Dispose();
            _selectionSelectedVisual = null;
            _selectionBaseVisual?.Dispose();
            _selectionBaseVisual = null;
            foreach (IDCompositionVisual tile in _canvasTileVisuals)
                tile.Dispose();
            _canvasTileVisuals.Clear();
            _canvasTileRects.Clear();
            _canvasVisual?.Dispose();
            _canvasVisual = null;
            _rootVisual?.Dispose();
            _rootVisual = null;
            _compositionTarget?.Dispose();
            _compositionTarget = null;
            _compositionDevice?.Dispose();
            _compositionDevice = null;
        }
    }
}
