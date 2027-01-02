using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas.Helpers;
using SharpGen.Runtime;
using Vortice;
using Vortice.D3DCompiler;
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
        private sealed class SharedVideoResource : IDisposable
        {
            internal ID3D11Texture2D Texture;
            internal ID3D11ShaderResourceView Srv;

            public void Dispose()
            {
                Srv?.Dispose();
                Texture?.Dispose();
                Srv = null;
                Texture = null;
            }
        }

        private static long _nextInstanceId;
        private readonly IntPtr _ownerHwnd;
        private readonly ID3D11Device _device;
        private readonly ID3D11DeviceContext _context;
        private readonly long _instanceId = Interlocked.Increment(ref _nextInstanceId);

        private IDCompositionDevice _compositionDevice;
        private IDCompositionDevice3 _compositionDevice3;
        private IDCompositionTarget _compositionTarget;
        private IDCompositionVisual _rootVisual;
        private IDCompositionVisual _backgroundVisual;
        private IDCompositionVisual _inkRootVisual;
        private IDCompositionVisual _canvasVisual;
        private IDCompositionVisual _wetInkVisualHost;
        private IDCompositionVisual _videoVisual;
        private IDCompositionVisual _videoContentVisual;
        private readonly List<IDCompositionVisual> _canvasTileVisuals = new();
        private readonly List<RawRect> _canvasTileRects = new();
        private readonly List<RawRect> _exclusionScreenRects = new();
        private IDXGISwapChain1 _swapChain;
        private ID3D11Texture2D _backBuffer;
        private IDXGISwapChain1 _retiredSwapChain;
        private ID3D11Texture2D _retiredBackBuffer;
        private IDXGISwapChain1 _backgroundSwapChain;
        private ID3D11Texture2D _backgroundBackBuffer;
        private ID3D11RenderTargetView _backgroundRtv;
        private ID3D11Texture2D _backgroundPatternTexture;
        private Color4 _backgroundColor = new Color4(0f, 0f, 0f, 0f);
        private int _backgroundPattern;
        private double _backgroundDpiX = 1.0;
        private double _backgroundDpiY = 1.0;
        private byte[] _backgroundBitmapPixels;
        private int _backgroundBitmapWidth;
        private int _backgroundBitmapHeight;
        private bool _backgroundUsesBitmap;
        private bool _backgroundPatternDirty = true;
        private bool _backgroundColorDirty = true;
        private bool _swapChainNeedsVisualBind;
        private IDXGISwapChain1 _videoSwapChain;
        private ID3D11Texture2D _videoBackBuffer;
        private ID3D11RenderTargetView _videoBackBufferRtv;
        private ID3D11Texture2D _videoSharedTexture;
        private ID3D11ShaderResourceView _videoSharedSrv;
        private SharedVideoResource _videoSharedResource;
        private readonly Dictionary<IntPtr, SharedVideoResource> _videoSharedResources = new();
        private IntPtr _videoSharedHandle;
        private ID3D11Texture2D _videoDynamicTexture;
        private ID3D11ShaderResourceView _videoDynamicSrv;
        private int _videoDynamicWidth;
        private int _videoDynamicHeight;
        private GpuVideoPixelFormat _videoDynamicFormat = GpuVideoPixelFormat.Unknown;
        private GpuVideoPixelFormat _videoSourceFormat = GpuVideoPixelFormat.Bgrx32;
        private ID3D11VertexShader _videoBlitVertexShader;
        private ID3D11PixelShader _videoBlitPixelShader;
        private ID3D11PixelShader _videoYuy2PixelShader;
        private ID3D11SamplerState _videoBlitSampler;
        private ID3D11RasterizerState _videoBlitRasterizer;
        private ID3D11Buffer _videoBlitParamBuffer;
        private int _videoBlitParamWidth = -1;
        private int _videoBlitParamHeight = -1;
        private ID3D11Texture2D _videoOutputTexture;
        private ID3D11RenderTargetView _videoOutputRtv;
        private ID3D11Texture2D _videoReadbackStaging;
        private int _videoWidth;
        private int _videoHeight;
        private int _lastVideoSourceWidth;
        private int _lastVideoSourceHeight;
        private bool _videoVisible;
        private bool _videoContentBound;
        private Matrix3x2 _videoAppliedTransform = Matrix3x2.Identity;

        private int _surfaceWidth;
        private int _surfaceHeight;
        private int _boundsX;
        private int _boundsY;
        private int _boundsWidth = 1;
        private int _boundsHeight = 1;
        private int _clientOffsetX;
        private int _clientOffsetY;
        private bool _boundsApplied;
        private bool _visible;
        private bool _rootAttached;
        private bool _directCanvasContent;
        private bool _canvasContentCleared;
        private bool _presentedAnyFrame;
        private bool _needsFullPresent = true;
        private bool _disposed;
        private Matrix3x2 _appliedTransform = Matrix3x2.Identity;
        private long _presentCount;
        private long _skippedPresentCount;
        private long _fullPresentCount;
        private long _dirtyPresentCount;
        private long _surfaceGeneration;
        private long _handoffCount;
        private bool _lastPresentWasSkipped;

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
        internal bool LastPresentWasSkipped => _lastPresentWasSkipped;
        internal bool NeedsFullPresent => _needsFullPresent;
        internal bool IsCanvasContentCleared => _canvasContentCleared;
        internal long InstanceId => _instanceId;
        internal int CanvasTileCount => _directCanvasContent ? 1 : _canvasTileVisuals.Count;
        internal int ExclusionRectCount => _exclusionScreenRects.Count;
        internal Matrix3x2 AppliedTransform => _appliedTransform;
        internal ID3D11Texture2D BackBuffer => _backBuffer;
        internal IDCompositionDevice CompositionDevice => _compositionDevice;
        internal IDCompositionDevice3 CompositionDevice3 => _compositionDevice3;
        internal IDCompositionVisual WetInkVisualHost => _wetInkVisualHost;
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
            try
            {
                _compositionDevice = DComp.DCompositionCreateDevice3<IDCompositionDevice>(dxgiDevice);
            }
            catch
            {
                // Windows 8/8.1 可能没有 DCompositionCreateDevice3；普通 DComp 仍可工作，
                // 只有 WinRT InkPresenter 的宿主路径会因缺少 Device3 自动退回独立小窗。
                DComp.DCompositionCreateDevice(dxgiDevice, out _compositionDevice).CheckError();
            }
            try
            {
                _compositionDevice3 = _compositionDevice.QueryInterface<IDCompositionDevice3>();
            }
            catch
            {
                _compositionDevice3 = null;
            }
            _compositionDevice.CreateTargetForHwnd(_ownerHwnd, true, out _compositionTarget)
                .CheckError();
            _compositionDevice.CreateVisual(out _rootVisual).CheckError();
            _compositionDevice.CreateVisual(out _backgroundVisual).CheckError();
            _compositionDevice.CreateVisual(out _inkRootVisual).CheckError();
            _compositionDevice.CreateVisual(out _canvasVisual).CheckError();
            _compositionDevice.CreateVisual(out _wetInkVisualHost).CheckError();
            _compositionDevice.CreateVisual(out _videoVisual).CheckError();
            _compositionDevice.CreateVisual(out _videoContentVisual).CheckError();
            _videoVisual.AddVisual(_videoContentVisual, false, null).CheckError();
            _rootVisual.AddVisual(_backgroundVisual, false, null).CheckError();
            _rootVisual.AddVisual(_videoVisual, true, _backgroundVisual).CheckError();
            _rootVisual.AddVisual(_inkRootVisual, true, _videoVisual).CheckError();
            _inkRootVisual.AddVisual(_canvasVisual, false, null).CheckError();
            _rootVisual.AddVisual(_wetInkVisualHost, true, _inkRootVisual).CheckError();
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

            try
            {
                if (!TryCreateSwapChain(
                        pixelWidth, pixelHeight, "active", out var swapChain, out var backBuffer,
                        out string failure))
                {
                    LastFailure = failure;
                    return false;
                }

                bool keepClearedContent = _canvasContentCleared;
                bool deferBindUntilPresent =
                    _rootAttached && _swapChain != null && !keepClearedContent;
                if (deferBindUntilPresent)
                {
                    DisposeRetiredSwapChain();
                    _retiredSwapChain = _swapChain;
                    _retiredBackBuffer = _backBuffer;
                }
                else
                {
                    ReleaseSwapChain();
                }

                _swapChain = swapChain;
                _backBuffer = backBuffer;
                _surfaceWidth = pixelWidth;
                _surfaceHeight = pixelHeight;
                _surfaceGeneration++;
                _needsFullPresent = true;
                _presentedAnyFrame = _rootAttached;
                EnsureBackgroundSwapChain(pixelWidth, pixelHeight);
                if (deferBindUntilPresent)
                {
                    // Keep the previously presented swap chain bound to DWM until the new
                    // swap chain receives its first Present1, avoiding a blank flash on resize.
                    _swapChainNeedsVisualBind = true;
                    PresentBackgroundCore(commit: true);
                }
                else
                {
                    _swapChainNeedsVisualBind = false;
                    if (keepClearedContent)
                    {
                        _canvasContentCleared = true;
                        SetCanvasTileContents(null);
                    }
                    else
                    {
                        SetCanvasTileContents(_swapChain);
                    }
                    PresentBackgroundCore(commit: false);
                    _compositionDevice.Commit().CheckError();
                }
                GpuInkZoomDiagnostics.Trace("dcomp-swapchain",
                    $"outcome=created size={pixelWidth}x{pixelHeight} buffers=2 " +
                    $"swapEffect=flip-sequential alpha=premultiplied format=BGRA8 " +
                    $"deferredBind={deferBindUntilPresent} " +
                    $"target=0x{_ownerHwnd.ToInt64():X} instance={_instanceId}");
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                if (!_rootAttached)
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

        private void EnsureBackgroundSwapChain(int pixelWidth, int pixelHeight)
        {
            try
            {
                if (_backgroundSwapChain != null
                    && _backgroundBackBuffer != null
                    && _backgroundRtv != null
                    && _backgroundBackBuffer.Description.Width == (uint)pixelWidth
                    && _backgroundBackBuffer.Description.Height == (uint)pixelHeight)
                {
                    return;
                }

                ReleaseBackgroundSwapChain();
                if (!TryCreateSwapChain(
                        pixelWidth,
                        pixelHeight,
                        "background",
                        out IDXGISwapChain1 swapChain,
                        out ID3D11Texture2D backBuffer,
                        out string failure))
                {
                    throw new InvalidOperationException(failure);
                }

                _backgroundSwapChain = swapChain;
                _backgroundBackBuffer = backBuffer;
                _backgroundRtv = _device.CreateRenderTargetView(backBuffer);
                _backgroundPatternTexture?.Dispose();
                _backgroundPatternTexture = null;
                _backgroundPatternDirty = true;
                _backgroundColorDirty = true;
            }
            catch (Exception ex)
            {
                ReleaseBackgroundSwapChain();
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 原生背景交换链创建失败，保持透明背景: {ex.Message}",
                    LogHelper.LogType.Warning);
            }
        }

        internal bool SetBackgroundColor(Color4 color)
            => SetBackground(color, 0, 1.0, 1.0);

        internal bool SetBackground(
            Color4 color,
            int pattern,
            double dpiX,
            double dpiY)
        {
            if (_disposed) return false;
            _backgroundColor = new Color4(
                Math.Clamp(color.R, 0f, 1f),
                Math.Clamp(color.G, 0f, 1f),
                Math.Clamp(color.B, 0f, 1f),
                Math.Clamp(color.A, 0f, 1f));
            _backgroundPattern = pattern == 1 ? 1 : pattern == 2 ? 2 : 0;
            _backgroundDpiX = double.IsFinite(dpiX) && dpiX > 0 ? dpiX : 1.0;
            _backgroundDpiY = double.IsFinite(dpiY) && dpiY > 0 ? dpiY : 1.0;
            _backgroundUsesBitmap = false;
            _backgroundBitmapPixels = null;
            _backgroundPatternDirty = true;
            _backgroundColorDirty = true;
            try
            {
                if (_backgroundSwapChain == null
                    && _boundsWidth > 1 && _boundsHeight > 1)
                {
                    EnsureBackgroundSwapChain(_boundsWidth, _boundsHeight);
                }
                return PresentBackgroundCore(commit: true);
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                return false;
            }
        }

        internal bool SetBackgroundBitmap(byte[] pixels, int width, int height)
        {
            if (_disposed || pixels == null || width <= 0 || height <= 0
                || pixels.Length < checked(width * height * 4))
            {
                return false;
            }
            _backgroundBitmapPixels = pixels;
            _backgroundBitmapWidth = width;
            _backgroundBitmapHeight = height;
            _backgroundUsesBitmap = true;
            _backgroundPatternDirty = true;
            _backgroundColorDirty = true;
            try
            {
                if (_backgroundSwapChain == null
                    && _boundsWidth > 1 && _boundsHeight > 1)
                {
                    EnsureBackgroundSwapChain(_boundsWidth, _boundsHeight);
                }
                return PresentBackgroundCore(commit: true);
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                return false;
            }
        }

        private bool PresentBackgroundCore(bool commit)
        {
            if (_disposed || _backgroundSwapChain == null
                || _backgroundRtv == null || _backgroundVisual == null)
            {
                return _backgroundColorDirty ? false : true;
            }

            if (!_backgroundUsesBitmap && _backgroundPattern == 0)
            {
                Color4 c = _backgroundColor;
                var premultiplied = new Color4(
                    c.R * c.A,
                    c.G * c.A,
                    c.B * c.A,
                    c.A);
                _context.ClearRenderTargetView(_backgroundRtv, premultiplied);
            }
            else
            {
                EnsureBackgroundPatternTexture(
                    (int)_backgroundBackBuffer.Description.Width,
                    (int)_backgroundBackBuffer.Description.Height);
                if (_backgroundPatternTexture == null)
                    return false;
                _context.CopyResource(_backgroundBackBuffer, _backgroundPatternTexture);
            }
            Result result = _backgroundSwapChain.Present1(
                0,
                PresentFlags.None,
                new PresentParameters());
            if (result.Failure)
                throw new InvalidOperationException(
                    $"Background Present1 failed: 0x{result.Code:X8}");
            _backgroundVisual.SetContent(_backgroundSwapChain).CheckError();
            _presentedAnyFrame = true;
            if (_visible && !_rootAttached)
                AttachRootCore();
            _backgroundColorDirty = false;
            if (commit)
                _compositionDevice.Commit().CheckError();
            return true;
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
            bool allowPresentSkip = false,
            GpuDCompHandoffTransaction handoff = null)
        {
            if (!IsActive || (!sourceAlreadyInBackBuffer && source == null))
            {
                handoff?.Cancel();
                return false;
            }

            _lastPresentWasSkipped = false;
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
                if (transformHandoff || forceAtomicHandoff || handoff != null)
                {
                    return PresentWithAtomicHandoff(
                        source,
                        sourceAlreadyInBackBuffer,
                        transformAfterPresent,
                        dpiX,
                        dpiY,
                        handoff);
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
                    _lastPresentWasSkipped = true;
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
                if (_swapChainNeedsVisualBind || _canvasContentCleared)
                {
                    SetCanvasTileContents(_swapChain);
                    _swapChainNeedsVisualBind = false;
                    _canvasContentCleared = false;
                    visualChanged = true;
                }
                if (transformAfterPresent.HasValue)
                    visualChanged |= SetTransformCore(transformAfterPresent.Value, dpiX, dpiY);
                if (visualChanged)
                {
                    _compositionDevice.Commit().CheckError();
                    DisposeRetiredSwapChain();
                }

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
            double dpiX,
            double dpiY,
            GpuDCompHandoffTransaction handoff = null)
        {
            IDXGISwapChain1 stagingChain = null;
            ID3D11Texture2D stagingBuffer = null;
            try
            {
                if (_surfaceWidth <= 0 || _surfaceHeight <= 0)
                {
                    handoff?.Cancel();
                    return false;
                }
                if (!TryCreateSwapChain(
                        _surfaceWidth, _surfaceHeight, "handoff",
                        out stagingChain, out stagingBuffer, out string failure))
                {
                    handoff?.Cancel();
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
                    handoff?.Cancel();
                    return false;
                }

                IDXGISwapChain1 retiredChain = _swapChain;
                ID3D11Texture2D retiredBuffer = _backBuffer;

                // Swap the exact frame and reset the gesture transform in one composition
                // transaction. The old transformed surface is never displayed with identity,
                // which is what caused the pre-roam frame to flash after releasing a gesture.
                RebuildCanvasTiles(commit: false);
                SetCanvasTileContents(stagingChain);
                _swapChainNeedsVisualBind = false;
                _canvasContentCleared = false;
                if (transformAfterPresent.HasValue)
                    SetTransformCore(transformAfterPresent.Value, dpiX, dpiY);
                handoff?.PrepareForCommit();
                _compositionDevice.Commit().CheckError();
                handoff?.MarkCommitted();

                _swapChain = stagingChain;
                _backBuffer = stagingBuffer;
                stagingChain = null;
                stagingBuffer = null;
                _surfaceGeneration++;
                _handoffCount++;

                DisposeRetiredSwapChain();
                retiredBuffer?.Dispose();
                retiredChain?.Dispose();

                FinishPresent(full: true);
                GpuInkZoomDiagnostics.Trace("dcomp-handoff",
                    $"outcome=ok transform={transformAfterPresent.HasValue} " +
                    $"size={_surfaceWidth}x{_surfaceHeight} generation={_surfaceGeneration}");
                return true;
            }
            catch (Exception ex)
            {
                handoff?.Cancel();
                stagingBuffer?.Dispose();
                stagingChain?.Dispose();
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-handoff",
                    $"outcome=exception exception={ex.GetType().Name}:{ex.Message}");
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
            HudDiagnosticsRuntime.NotifyNativeWindowFrame(_ownerHwnd);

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
            _inkRootVisual.SetTransform(physical).CheckError();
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

        internal bool PresentVideoFrame(
            IntPtr sharedHandle,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight)
        {
            if (!IsActive || _compositionDevice == null
                || sharedHandle == IntPtr.Zero
                || sourceWidth <= 0 || sourceHeight <= 0
                || outputWidth <= 0 || outputHeight <= 0)
                return false;
            try
            {
                if (_videoSharedTexture == null || _videoSharedHandle != sharedHandle)
                {
                    if (!_videoSharedResources.TryGetValue(
                            sharedHandle, out SharedVideoResource sharedResource))
                    {
                        ID3D11Texture2D sharedTexture =
                            _device.OpenSharedResource<ID3D11Texture2D>(sharedHandle);
                        if (sharedTexture != null)
                        {
                            sharedResource = new SharedVideoResource
                            {
                                Texture = sharedTexture,
                                Srv = _device.CreateShaderResourceView(sharedTexture)
                            };
                            _videoSharedResources[sharedHandle] = sharedResource;
                        }
                    }
                    _videoSharedResource = sharedResource;
                    _videoSharedTexture = sharedResource?.Texture;
                    _videoSharedSrv = sharedResource?.Srv;
                    _videoSharedHandle = sharedHandle;
                }
                if (_videoSharedTexture == null || _videoSharedSrv == null)
                    return false;
                Texture2DDescription sharedTextureDescription =
                    _videoSharedTexture.Description;
                _videoSourceFormat = sharedTextureDescription.Format == Format.R8G8_UNorm
                    ? GpuVideoPixelFormat.Yuy2
                    : GpuVideoPixelFormat.Bgrx32;
                return PresentVideoFrameCore(
                    _videoSharedTexture,
                    _videoSharedSrv,
                    sourceWidth,
                    sourceHeight,
                    outputWidth,
                    outputHeight,
                    _videoSourceFormat);
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                ReleaseVideoSwapChain();
                try { _videoContentVisual?.SetContent(null); } catch { }
                return false;
            }
        }

        internal unsafe bool PresentVideoFrame(
            IntPtr bgrxBuffer,
            int sourceWidth,
            int sourceHeight,
            int sourceStride,
            int outputWidth,
            int outputHeight)
            => PresentVideoFrame(
                bgrxBuffer,
                sourceWidth,
                sourceHeight,
                sourceStride,
                GpuVideoPixelFormat.Bgrx32,
                topDown: true,
                outputWidth,
                outputHeight);

        internal unsafe bool PresentVideoFrame(
            IntPtr buffer,
            int sourceWidth,
            int sourceHeight,
            int sourceStride,
            GpuVideoPixelFormat format,
            bool topDown,
            int outputWidth,
            int outputHeight)
        {
            int bytesPerPixel = format == GpuVideoPixelFormat.Yuy2 ? 2 : 4;
            if (!IsActive || _compositionDevice == null
                || buffer == IntPtr.Zero
                || sourceWidth <= 0 || sourceHeight <= 0
                || sourceStride < sourceWidth * bytesPerPixel
                || format == GpuVideoPixelFormat.Unknown
                || outputWidth <= 0 || outputHeight <= 0)
                return false;
            try
            {
                EnsureDynamicVideoTexture(sourceWidth, sourceHeight, format);
                var mapped = _context.Map(
                    _videoDynamicTexture, 0, MapMode.WriteDiscard);
                try
                {
                    int rowBytes = sourceWidth * bytesPerPixel;
                    byte* src = (byte*)buffer;
                    byte* dst = (byte*)mapped.DataPointer;
                    for (int y = 0; y < sourceHeight; y++)
                    {
                        int sourceY = topDown ? y : sourceHeight - 1 - y;
                        Buffer.MemoryCopy(
                            src + (long)sourceY * sourceStride,
                            dst + (long)y * mapped.RowPitch,
                            mapped.RowPitch,
                            rowBytes);
                    }
                }
                finally
                {
                    _context.Unmap(_videoDynamicTexture, 0);
                }
                _videoSharedTexture = _videoDynamicTexture;
                _videoSharedSrv = _videoDynamicSrv;
                _videoSourceFormat = format;
                _videoSharedResource = null;
                _videoSharedHandle = IntPtr.Zero;
                return PresentVideoFrameCore(
                    _videoDynamicTexture,
                    _videoDynamicSrv,
                    sourceWidth,
                    sourceHeight,
                    outputWidth,
                    outputHeight,
                    format);
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                return false;
            }
        }

        private bool PresentVideoFrameCore(
            ID3D11Texture2D sourceTexture,
            ID3D11ShaderResourceView sourceSrv,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight,
            GpuVideoPixelFormat sourceFormat)
        {
            _lastVideoSourceWidth = sourceWidth;
            _lastVideoSourceHeight = sourceHeight;
            _videoSourceFormat = sourceFormat;
            if (_videoSwapChain == null || _videoBackBuffer == null
                || _videoWidth != outputWidth || _videoHeight != outputHeight)
            {
                ReleaseVideoSwapChain();
                if (!TryCreateSwapChain(outputWidth, outputHeight, "video",
                        out IDXGISwapChain1 swapChain,
                        out ID3D11Texture2D backBuffer,
                        out string failure))
                {
                    LastFailure = failure;
                    return false;
                }
                _videoSwapChain = swapChain;
                _videoBackBuffer = backBuffer;
                EnsureVideoBackBufferRtv();
                _videoWidth = outputWidth;
                _videoHeight = outputHeight;
            }

            Texture2DDescription sourceDesc = sourceTexture.Description;
            if (sourceWidth == outputWidth && sourceHeight == outputHeight
                && sourceFormat == GpuVideoPixelFormat.Bgrx32
                && sourceDesc.Format == Format.B8G8R8A8_UNorm)
            {
                _context.CopyResource(_videoBackBuffer, sourceTexture);
            }
            else if (!BlitVideoFrameToTarget(
                         sourceSrv,
                         sourceWidth,
                         sourceHeight,
                         outputWidth,
                         outputHeight,
                         sourceFormat,
                         _videoBackBufferRtv))
            {
                return false;
            }
            if (_visible && !_rootAttached)
                AttachRootCore();
            if (_videoVisible && !_videoContentBound)
            {
                _videoContentVisual.SetContent(_videoSwapChain).CheckError();
                _compositionDevice.Commit().CheckError();
                _videoContentBound = true;
            }
            if (!_videoAppliedTransform.IsIdentity)
                _videoVisual.SetTransform(_videoAppliedTransform).CheckError();

            var presentResult = _videoSwapChain.Present1(
                0, PresentFlags.None, new PresentParameters());
            if (presentResult.Failure)
            {
                LastFailure = $"Video Present1 failed: 0x{presentResult.Code:X8}";
                return false;
            }
            if (!_videoAppliedTransform.IsIdentity)
                _videoVisual.SetTransform(_videoAppliedTransform).CheckError();
            _compositionDevice.Commit().CheckError();
            return true;
        }

        private bool BlitVideoFrameToTarget(
            ID3D11ShaderResourceView sourceSrv,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight,
            GpuVideoPixelFormat sourceFormat,
            ID3D11RenderTargetView outputRtv)
        {
            try
            {
                EnsureVideoBlitResources();
                if (sourceSrv == null || outputRtv == null)
                    return false;
                if (sourceFormat == GpuVideoPixelFormat.Yuy2)
                    UpdateVideoYuy2Parameters(sourceWidth, sourceHeight);
                _context.OMSetRenderTargets(outputRtv);
                _context.RSSetViewport(0, 0, outputWidth, outputHeight);
                _context.RSSetState(_videoBlitRasterizer);
                _context.IASetInputLayout(null);
                _context.IASetPrimitiveTopology(Vortice.Direct3D.PrimitiveTopology.TriangleList);
                _context.VSSetShader(_videoBlitVertexShader);
                _context.PSSetShader(
                    sourceFormat == GpuVideoPixelFormat.Yuy2
                        ? _videoYuy2PixelShader
                        : _videoBlitPixelShader);
                _context.PSSetShaderResource(0, sourceSrv);
                if (sourceFormat == GpuVideoPixelFormat.Yuy2)
                {
                    _context.PSSetConstantBuffer(0, _videoBlitParamBuffer);
                }
                else
                {
                    _context.PSSetSampler(0, _videoBlitSampler);
                }
                _context.Draw(3, 0);
                _context.PSSetShaderResource(0, null);
                _context.PSSetSampler(0, null);
                _context.PSSetConstantBuffer(0, null);
                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = "摄像头画面 D3D11 缩放失败: " + ex.Message;
                return false;
            }
        }

        private void EnsureVideoBackBufferRtv()
        {
            if (_videoBackBuffer == null || _videoBackBufferRtv != null)
                return;
            _videoBackBufferRtv = _device.CreateRenderTargetView(_videoBackBuffer);
        }

        private void UpdateVideoYuy2Parameters(int width, int height)
        {
            if (_videoBlitParamBuffer == null)
            {
                _videoBlitParamBuffer = _device.CreateBuffer(new BufferDescription
                {
                    ByteWidth = 16,
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ConstantBuffer,
                    CPUAccessFlags = CpuAccessFlags.Write,
                    MiscFlags = ResourceOptionFlags.None
                });
            }
            if (_videoBlitParamWidth == width && _videoBlitParamHeight == height)
                return;
            var constants = new[] { width, height, 0, 0 };
            var mapped = _context.Map(
                _videoBlitParamBuffer, 0, MapMode.WriteDiscard);
            try
            {
                Marshal.Copy(constants, 0, mapped.DataPointer, constants.Length);
            }
            finally
            {
                _context.Unmap(_videoBlitParamBuffer, 0);
            }
            _videoBlitParamWidth = width;
            _videoBlitParamHeight = height;
        }

        private void EnsureDynamicVideoTexture(
            int width,
            int height,
            GpuVideoPixelFormat format)
        {
            if (_videoDynamicTexture != null && _videoDynamicSrv != null
                && _videoDynamicWidth == width && _videoDynamicHeight == height
                && _videoDynamicFormat == format)
            {
                return;
            }
            _videoDynamicSrv?.Dispose();
            _videoDynamicSrv = null;
            _videoDynamicTexture?.Dispose();
            _videoDynamicTexture = null;
            _videoDynamicWidth = width;
            _videoDynamicHeight = height;
            _videoDynamicFormat = format;
            _videoDynamicTexture = _device.CreateTexture2D(
                new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = format == GpuVideoPixelFormat.Yuy2
                        ? Format.R8G8_UNorm
                        : Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Dynamic,
                    BindFlags = BindFlags.ShaderResource,
                    CPUAccessFlags = CpuAccessFlags.Write,
                    MiscFlags = ResourceOptionFlags.None
                });
            _videoDynamicSrv = _device.CreateShaderResourceView(_videoDynamicTexture);
        }

        private void EnsureVideoBlitResources()
        {
            if (_videoBlitVertexShader != null && _videoBlitPixelShader != null
                && _videoYuy2PixelShader != null
                && _videoBlitSampler != null)
                return;
            const string shaderSource = @"
Texture2D<float4> gTexture : register(t0);
SamplerState gSampler : register(s0);

struct PSInput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

PSInput VSMain(uint vertexId : SV_VertexID)
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    PSInput output;
    output.TexCoord = uv;
    output.Position = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return output;
}

float4 PSMain(PSInput input) : SV_Target
{
    float4 color = gTexture.Sample(gSampler, input.TexCoord);
    return float4(color.rgb, 1.0);
}
";
            const string yuy2ShaderSource = @"
cbuffer SourceSizeBuffer : register(b0)
{
    uint2 gSourceSize;
    uint2 gPadding;
};

Texture2D<float2> gSource : register(t0);

struct PSInput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

float4 PSMain(PSInput input) : SV_Target
{
    uint x = min((uint)(input.TexCoord.x * gSourceSize.x), gSourceSize.x - 1);
    uint y = min((uint)(input.TexCoord.y * gSourceSize.y), gSourceSize.y - 1);
    uint px = x & ~1u;
    float yv = gSource.Load(int3(x, y, 0)).x;
    float uv = gSource.Load(int3(px, y, 0)).y;
    float vv = gSource.Load(int3(px + 1, y, 0)).y;
    float yy = (yv - 16.0 / 255.0) * 1.164;
    float u = uv - 0.5;
    float v = vv - 0.5;
    float3 rgb = float3(
        yy + 1.596 * v,
        yy - 0.391 * u - 0.813 * v,
        yy + 2.018 * u);
    return float4(saturate(rgb), 1.0);
}
";
            byte[] vs = Compiler.Compile(
                shaderSource, "VSMain", "BoothVideoBlit.hlsl", "vs_4_0").ToArray();
            byte[] ps = Compiler.Compile(
                shaderSource, "PSMain", "BoothVideoBlit.hlsl", "ps_4_0").ToArray();
            byte[] yuy2Ps = Compiler.Compile(
                yuy2ShaderSource, "PSMain", "BoothVideoBlitYuy2.hlsl", "ps_4_0").ToArray();
            _videoBlitVertexShader = _device.CreateVertexShader(vs);
            _videoBlitPixelShader = _device.CreatePixelShader(ps);
            _videoYuy2PixelShader = _device.CreatePixelShader(yuy2Ps);
            _videoBlitSampler = _device.CreateSamplerState(new SamplerDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                MipLODBias = 0f,
                MaxAnisotropy = 1,
                ComparisonFunc = ComparisonFunction.Never,
                BorderColor = new Color4(0f, 0f, 0f, 0f),
                MinLOD = 0f,
                MaxLOD = float.MaxValue
            });
            _videoBlitRasterizer = _device.CreateRasterizerState(
                new RasterizerDescription
                {
                    FillMode = FillMode.Solid,
                    CullMode = CullMode.None,
                    DepthClipEnable = false,
                    ScissorEnable = false
                });
        }

        private void ReleaseVideoBlitResources()
        {
            _videoBlitVertexShader?.Dispose();
            _videoBlitVertexShader = null;
            _videoBlitPixelShader?.Dispose();
            _videoBlitPixelShader = null;
            _videoYuy2PixelShader?.Dispose();
            _videoYuy2PixelShader = null;
            _videoBlitSampler?.Dispose();
            _videoBlitSampler = null;
            _videoBlitRasterizer?.Dispose();
            _videoBlitRasterizer = null;
            _videoBlitParamBuffer?.Dispose();
            _videoBlitParamBuffer = null;
            _videoBlitParamWidth = -1;
            _videoBlitParamHeight = -1;
        }

        internal unsafe BitmapSource CaptureVideoFrame()
        {
            if (_videoSharedTexture == null
                || _lastVideoSourceWidth <= 0 || _lastVideoSourceHeight <= 0)
            {
                return null;
            }
            if (_videoSourceFormat != GpuVideoPixelFormat.Yuy2)
            {
                return CaptureTexture(
                    _videoSharedTexture,
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight);
            }
            if (!EnsureCaptureOutputTexture(
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight)
                || !BlitVideoFrameToTarget(
                    _videoSharedSrv,
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight,
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight,
                    GpuVideoPixelFormat.Yuy2,
                    _videoOutputRtv))
            {
                return null;
            }
            return CaptureTexture(
                _videoOutputTexture,
                _lastVideoSourceWidth,
                _lastVideoSourceHeight);
        }

        internal unsafe BitmapSource CaptureVideoOutputFrame()
        {
            if (_videoSharedSrv == null || _videoWidth <= 0 || _videoHeight <= 0)
                return null;
            if (!EnsureCaptureOutputTexture(_videoWidth, _videoHeight)
                || !BlitVideoFrameToTarget(
                    _videoSharedSrv,
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight,
                    _videoWidth,
                    _videoHeight,
                    _videoSourceFormat,
                    _videoOutputRtv))
            {
                return null;
            }
            return CaptureTexture(_videoOutputTexture, _videoWidth, _videoHeight);
        }

        private bool EnsureCaptureOutputTexture(int width, int height)
        {
            if (_videoOutputTexture != null && _videoOutputRtv != null
                && _videoOutputTexture.Description.Width == (uint)width
                && _videoOutputTexture.Description.Height == (uint)height)
            {
                return true;
            }
            _videoOutputRtv?.Dispose();
            _videoOutputRtv = null;
            _videoOutputTexture?.Dispose();
            _videoOutputTexture = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                MiscFlags = ResourceOptionFlags.None
            });
            _videoOutputRtv = _device.CreateRenderTargetView(_videoOutputTexture);
            return true;
        }

        private unsafe BitmapSource CaptureTexture(
            ID3D11Texture2D captureSource,
            int captureWidth,
            int captureHeight)
        {
            if (captureSource == null || captureWidth <= 0 || captureHeight <= 0)
                return null;
            try
            {
                if (_videoReadbackStaging == null
                    || _videoReadbackStaging.Description.Width != (uint)captureWidth
                    || _videoReadbackStaging.Description.Height != (uint)captureHeight)
                {
                    _videoReadbackStaging?.Dispose();
                    _videoReadbackStaging = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)captureWidth,
                        Height = (uint)captureHeight,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Staging,
                        BindFlags = BindFlags.None,
                        CPUAccessFlags = CpuAccessFlags.Read,
                        MiscFlags = ResourceOptionFlags.None
                    });
                }
                _context.CopyResource(_videoReadbackStaging, captureSource);
                var mapped = _context.Map(_videoReadbackStaging, 0, MapMode.Read);
                try
                {
                    int stride = captureWidth * 4;
                    byte[] pixels = new byte[stride * captureHeight];
                    for (int y = 0; y < captureHeight; y++)
                    {
                        Marshal.Copy(
                            IntPtr.Add(mapped.DataPointer, checked((int)(y * mapped.RowPitch))),
                            pixels,
                            y * stride,
                            stride);
                    }
                    BitmapSource bitmap = BitmapSource.Create(
                        captureWidth,
                        captureHeight,
                        96,
                        96,
                        PixelFormats.Bgra32,
                        null,
                        pixels,
                        stride);
                    if (bitmap.CanFreeze)
                        bitmap.Freeze();
                    return bitmap;
                }
                finally
                {
                    _context.Unmap(_videoReadbackStaging, 0);
                }
            }
            catch
            {
                return null;
            }
        }

        internal bool SetVideoVisible(bool visible)
        {
            if (_disposed || _compositionDevice == null || _videoVisual == null)
                return false;
            if (_videoVisible == visible && _videoSwapChain != null)
                return true;
            try
            {
                _videoVisible = visible;
                bool shouldBind = visible && _videoSwapChain != null;
                _videoContentVisual.SetContent(shouldBind ? _videoSwapChain : null).CheckError();
                _videoContentBound = shouldBind;
                if (_videoSwapChain != null && !_videoAppliedTransform.IsIdentity)
                    _videoVisual.SetTransform(_videoAppliedTransform).CheckError();
                _compositionDevice.Commit().CheckError();
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal bool SetVideoTransform(Matrix3x2 physicalTransform)
        {
            if (_disposed || _compositionDevice == null || _videoVisual == null)
                return false;
            if (!float.IsFinite(physicalTransform.M11)
                || !float.IsFinite(physicalTransform.M12)
                || !float.IsFinite(physicalTransform.M21)
                || !float.IsFinite(physicalTransform.M22)
                || !float.IsFinite(physicalTransform.M31)
                || !float.IsFinite(physicalTransform.M32))
                return false;
            if (MatrixNearlyEqual(_videoAppliedTransform, physicalTransform))
                return true;
            try
            {
                _videoVisual.SetTransform(physicalTransform).CheckError();
                _videoAppliedTransform = physicalTransform;
                _compositionDevice.Commit().CheckError();
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal void ClearVideo()
        {
            if (_disposed) return;
            try
            {
                ReleaseVideoSwapChain();
                foreach (SharedVideoResource resource in _videoSharedResources.Values)
                    resource.Dispose();
                _videoSharedResources.Clear();
                _videoSharedResource = null;
                _videoSharedTexture = null;
                _videoSharedSrv = null;
                _videoSharedHandle = IntPtr.Zero;
                _videoDynamicSrv?.Dispose();
                _videoDynamicSrv = null;
                _videoDynamicTexture?.Dispose();
                _videoDynamicTexture = null;
                _videoDynamicWidth = 0;
                _videoDynamicHeight = 0;
                _videoDynamicFormat = GpuVideoPixelFormat.Unknown;
                _videoSourceFormat = GpuVideoPixelFormat.Bgrx32;
                _lastVideoSourceWidth = 0;
                _lastVideoSourceHeight = 0;
                _videoAppliedTransform = Matrix3x2.Identity;
                _videoVisible = false;
                _videoContentVisual?.SetContent(null);
                _compositionDevice?.Commit();
            }
            catch { }
        }

        internal void SetBounds(int x, int y, int width, int height, int clientOffsetX = 0, int clientOffsetY = 0)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            bool offsetChanged = clientOffsetX != _clientOffsetX || clientOffsetY != _clientOffsetY;
            if (x == _boundsX && y == _boundsY
                && width == _boundsWidth && height == _boundsHeight
                && !offsetChanged
                && _boundsApplied)
                return;

            _boundsX = x;
            _boundsY = y;
            _boundsWidth = width;
            _boundsHeight = height;
            _clientOffsetX = clientOffsetX;
            _clientOffsetY = clientOffsetY;
            _boundsApplied = true;
            if (offsetChanged && _canvasVisual != null && _compositionDevice != null)
            {
                _canvasVisual.SetOffsetX(_clientOffsetX).CheckError();
                _canvasVisual.SetOffsetY(_clientOffsetY).CheckError();
            }
            RebuildCanvasTiles(commit: !offsetChanged);
            if (offsetChanged && _compositionDevice != null)
                _compositionDevice.Commit().CheckError();
            GpuInkZoomDiagnostics.TraceThrottled(
                "dcomp-bounds",
                "dcomp-presenter-bounds",
                $"bounds=({x},{y},{width},{height}) offset=({clientOffsetX},{clientOffsetY}) target=0x{_ownerHwnd.ToInt64():X}",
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

        private void RebuildCanvasTiles(bool commit = true)
        {
            if (_compositionDevice == null || _canvasVisual == null)
                return;

            IUnknown activeContent = _canvasContentCleared
                ? null
                : (_swapChainNeedsVisualBind ? _retiredSwapChain : _swapChain);

            if (_exclusionScreenRects.Count == 0)
            {
                if (_directCanvasContent && _canvasTileVisuals.Count == 0
                    && _canvasTileRects.Count == 0)
                    return;

                _canvasVisual.RemoveAllVisuals().CheckError();
                _canvasVisual.SetContent(activeContent).CheckError();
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
                tile.SetContent(activeContent);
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

        /// <summary>
        /// Removes the dry-ink swapchain content from the retained composition tree without
        /// releasing the presenter or its shared wet-ink visual host. Present() rebinds the
        /// retained swapchain after the next complete frame is ready.
        /// </summary>
        internal bool ClearInkContent()
        {
            if (_disposed || _compositionDevice == null || _canvasVisual == null)
                return false;
            if (_canvasContentCleared)
                return true;

            try
            {
                SetCanvasTileContents(null);
                _canvasContentCleared = true;
                _needsFullPresent = true;
                _compositionDevice.Commit().CheckError();
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = "清空 DComp 干墨视觉失败: " + ex.Message;
                GpuInkZoomDiagnostics.Warning(
                    "dcomp-clear-ink",
                    $"outcome=failed exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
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
            GpuInkZoomDiagnostics.Trace("dcomp-root-attach",
                $"target=0x{_ownerHwnd.ToInt64():X} visible={_visible} " +
                $"presented={_presentedAnyFrame} instance={_instanceId}");
        }

        private void DetachRootCore()
        {
            if (!_rootAttached || _compositionTarget == null)
                return;
            _compositionTarget.SetRoot(null).CheckError();
            _rootAttached = false;
            GpuInkZoomDiagnostics.Trace("dcomp-root-detach",
                $"target=0x{_ownerHwnd.ToInt64():X} instance={_instanceId}");
        }

        internal bool EnsureCompositionRootAttached()
        {
            if (_disposed || _compositionDevice == null
                || _compositionTarget == null || _rootVisual == null)
                return false;
            try
            {
                _visible = true;
                if (!_rootAttached)
                    AttachRootCore();
                if (_backgroundSwapChain != null && _backgroundColorDirty)
                    PresentBackgroundCore(commit: false);
                _compositionDevice.Commit().CheckError();
                return _rootAttached;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("dcomp-root-attach",
                    $"outcome=failed target=0x{_ownerHwnd.ToInt64():X} " +
                    $"exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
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

        private void DisposeRetiredSwapChain()
        {
            _retiredBackBuffer?.Dispose();
            _retiredBackBuffer = null;
            _retiredSwapChain?.Dispose();
            _retiredSwapChain = null;
        }

        private void ReleaseSwapChain()
        {
            SetCanvasTileContents(null);
            _swapChainNeedsVisualBind = false;
            _canvasContentCleared = false;
            DisposeRetiredSwapChain();
            _backBuffer?.Dispose();
            _backBuffer = null;
            _swapChain?.Dispose();
            _swapChain = null;
            _surfaceWidth = 0;
            _surfaceHeight = 0;
            _needsFullPresent = true;
            _presentedAnyFrame = false;
            _appliedTransform = Matrix3x2.Identity;
            try { _inkRootVisual?.SetTransform(Matrix3x2.Identity); } catch { }
        }

        private void ReleaseBackgroundSwapChain()
        {
            try { _backgroundVisual?.SetContent(null); } catch { }
            _backgroundPatternTexture?.Dispose();
            _backgroundPatternTexture = null;
            _backgroundRtv?.Dispose();
            _backgroundRtv = null;
            _backgroundBackBuffer?.Dispose();
            _backgroundBackBuffer = null;
            _backgroundSwapChain?.Dispose();
            _backgroundSwapChain = null;
            _backgroundColorDirty = true;
            _backgroundPatternDirty = true;
        }

        private void EnsureBackgroundPatternTexture(int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (_backgroundPatternTexture != null
                && !_backgroundPatternDirty
                && _backgroundPatternTexture.Description.Width == (uint)width
                && _backgroundPatternTexture.Description.Height == (uint)height)
            {
                return;
            }

            _backgroundPatternTexture?.Dispose();
            _backgroundPatternTexture = null;
            byte[] pixels = _backgroundUsesBitmap && _backgroundBitmapPixels != null
                ? GpuInkBackgroundPattern.ResizePremultipliedBgra(
                    _backgroundBitmapPixels,
                    _backgroundBitmapWidth,
                    _backgroundBitmapHeight,
                    width,
                    height)
                : GpuInkBackgroundPattern.CreatePremultipliedBgra(
                    width, height, _backgroundColor,
                    _backgroundPattern, _backgroundDpiX, _backgroundDpiY);
            ID3D11Texture2D staging = null;
            try
            {
                _backgroundPatternTexture = _device.CreateTexture2D(
                    new Texture2DDescription
                    {
                        Width = (uint)width,
                        Height = (uint)height,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.B8G8R8A8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.ShaderResource,
                        CPUAccessFlags = CpuAccessFlags.None,
                        MiscFlags = ResourceOptionFlags.None
                    });
                staging = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Write,
                    MiscFlags = ResourceOptionFlags.None
                });
                var mapped = _context.Map(staging, 0, MapMode.Write);
                try
                {
                    int rowBytes = width * 4;
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(
                            pixels,
                            y * rowBytes,
                            IntPtr.Add(mapped.DataPointer,
                                checked((int)(y * mapped.RowPitch))),
                            rowBytes);
                    }
                }
                finally
                {
                    _context.Unmap(staging, 0);
                }
                _context.CopyResource(_backgroundPatternTexture, staging);
                _backgroundPatternDirty = false;
            }
            catch (Exception ex)
            {
                LastFailure = "背景图案纹理创建失败: " + ex.Message;
                LogHelper.WriteLogToFile(
                    $"[GpuInk] {LastFailure}",
                    LogHelper.LogType.Warning);
                _backgroundPatternTexture?.Dispose();
                _backgroundPatternTexture = null;
            }
            finally
            {
                staging?.Dispose();
            }
        }

        private void ReleaseVideoSwapChain()
        {
            _videoContentVisual?.SetContent(null);
            _videoContentBound = false;
            _videoBackBufferRtv?.Dispose();
            _videoBackBufferRtv = null;
            _videoOutputRtv?.Dispose();
            _videoOutputRtv = null;
            _videoOutputTexture?.Dispose();
            _videoOutputTexture = null;
            _videoBackBuffer?.Dispose();
            _videoBackBuffer = null;
            _videoSwapChain?.Dispose();
            _videoSwapChain = null;
            _videoWidth = 0;
            _videoHeight = 0;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;

            ReleaseSwapChain();
            ReleaseBackgroundSwapChain();
            ReleaseVideoSwapChain();
            ReleaseVideoBlitResources();
            foreach (SharedVideoResource resource in _videoSharedResources.Values)
                resource.Dispose();
            _videoSharedResources.Clear();
            _videoSharedResource = null;
            _videoSharedTexture = null;
            _videoSharedSrv = null;
            _videoDynamicSrv?.Dispose();
            _videoDynamicSrv = null;
            _videoDynamicTexture?.Dispose();
            _videoDynamicTexture = null;
            _videoOutputRtv?.Dispose();
            _videoOutputRtv = null;
            _videoReadbackStaging?.Dispose();
            _videoReadbackStaging = null;
            try { DetachRootCore(); } catch { }
            try { _compositionDevice?.Commit(); } catch { }

            foreach (IDCompositionVisual tile in _canvasTileVisuals)
                tile.Dispose();
            _canvasTileVisuals.Clear();
            _canvasTileRects.Clear();
            _canvasVisual?.Dispose();
            _canvasVisual = null;
            _wetInkVisualHost?.Dispose();
            _wetInkVisualHost = null;
            _videoContentVisual?.Dispose();
            _videoContentVisual = null;
            _videoVisual?.Dispose();
            _videoVisual = null;
            _inkRootVisual?.Dispose();
            _inkRootVisual = null;
            _backgroundVisual?.Dispose();
            _backgroundVisual = null;
            _rootVisual?.Dispose();
            _rootVisual = null;
            _compositionTarget?.Dispose();
            _compositionTarget = null;
            _compositionDevice3?.Dispose();
            _compositionDevice3 = null;
            _compositionDevice?.Dispose();
            _compositionDevice = null;
        }
    }
}
