using Ink_Canvas.Helpers;
using SharpGen.Runtime;
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Vortice;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace Ink_Canvas.Ink.Gpu
{
    /// <summary>
    /// Direct3D 11 presenter for environments without DirectComposition, most notably
    /// Windows 7. The presenter owns an HWND swap chain, composites the retained dry-ink
    /// texture over the configured background, and presents directly through DWM.
    /// </summary>
    internal sealed class GpuInkHwndSwapChainPresenter : IDisposable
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
        private readonly long _instanceId = System.Threading.Interlocked.Increment(ref _nextInstanceId);

        private IDXGISwapChain1 _swapChain;
        private ID3D11Texture2D _backBuffer;
        private ID3D11RenderTargetView _backBufferRtv;
        private ID3D11Texture2D _backgroundPatternTexture;
        private ID3D11VertexShader _compositeVertexShader;
        private ID3D11PixelShader _compositePixelShader;
        private ID3D11SamplerState _compositeSampler;
        private ID3D11RasterizerState _compositeRasterizer;
        private ID3D11BlendState _premultipliedOverBlend;
        private ID3D11Texture2D _cachedSource;
        private ID3D11ShaderResourceView _cachedSourceSrv;
        private ID3D11Texture2D _lastInkSource;

        private SharedVideoResource _videoSharedResource;
        private readonly Dictionary<IntPtr, SharedVideoResource> _videoSharedResources = new();
        private IntPtr _videoSharedHandle;
        private ID3D11Texture2D _videoDynamicTexture;
        private ID3D11ShaderResourceView _videoDynamicSrv;
        private int _videoDynamicWidth;
        private int _videoDynamicHeight;
        private GpuVideoPixelFormat _videoDynamicFormat = GpuVideoPixelFormat.Unknown;
        private GpuVideoPixelFormat _videoSourceFormat = GpuVideoPixelFormat.Bgrx32;
        private ID3D11Texture2D _videoActiveSourceTexture;
        private ID3D11ShaderResourceView _videoActiveSourceSrv;
        private ID3D11Texture2D _videoOutputTexture;
        private ID3D11ShaderResourceView _videoOutputSrv;
        private ID3D11RenderTargetView _videoOutputRtv;
        private ID3D11Texture2D _videoReadbackStaging;
        private ID3D11VertexShader _videoBlitVertexShader;
        private ID3D11PixelShader _videoBlitPixelShader;
        private ID3D11PixelShader _videoBlitYuy2PixelShader;
        private ID3D11Buffer _videoBlitParamBuffer;
        private ID3D11VertexShader _videoDrawVertexShader;
        private ID3D11PixelShader _videoDrawPixelShader;
        private ID3D11PixelShader _videoDrawYuy2PixelShader;
        private ID3D11SamplerState _videoSampler;
        private ID3D11RasterizerState _videoRasterizer;
        private ID3D11Buffer _videoTransformBuffer;
        private int _videoWidth;
        private int _videoHeight;
        private int _videoSourceWidth;
        private int _videoSourceHeight;
        private int _lastVideoSourceWidth;
        private int _lastVideoSourceHeight;
        private bool _videoVisible;
        private bool _hasVideoFrame;
        private bool _videoNeedsComposite;
        private Matrix3x2 _videoTransform = Matrix3x2.Identity;

        private Color4 _backgroundColor = new Color4(0f, 0f, 0f, 0f);
        private int _backgroundPattern;
        private double _backgroundDpiX = 1.0;
        private double _backgroundDpiY = 1.0;
        private byte[] _backgroundBitmapPixels;
        private int _backgroundBitmapWidth;
        private int _backgroundBitmapHeight;
        private bool _backgroundUsesBitmap;
        private bool _backgroundPatternDirty = true;
        private int _surfaceWidth;
        private int _surfaceHeight;
        private bool _dwmTransparencyEnabled;
        private bool _lastPresentWasSkipped;
        private bool _needsFullPresent = true;
        private bool _disposed;
        private long _presentCount;
        private long _surfaceGeneration;

        internal bool IsActive =>
            !_disposed && _ownerHwnd != IntPtr.Zero
            && _swapChain != null && _backBuffer != null && _backBufferRtv != null;

        internal IntPtr TargetHwnd => _ownerHwnd;
        internal bool IsVisible => !_disposed && _ownerHwnd != IntPtr.Zero;
        internal int SurfaceWidth => _surfaceWidth;
        internal int SurfaceHeight => _surfaceHeight;
        internal long PresentCount => _presentCount;
        internal long SurfaceGeneration => _surfaceGeneration;
        internal bool LastPresentWasSkipped => _lastPresentWasSkipped;
        internal bool NeedsFullPresent => _needsFullPresent;
        internal long InstanceId => _instanceId;
        internal bool UsesDwmTransparency => _dwmTransparencyEnabled;
        internal ID3D11Texture2D BackBuffer => _backBuffer;
        internal bool HasVideoFrame => _hasVideoFrame;
        internal bool VideoVisible => _videoVisible;
        internal string LastFailure { get; private set; }

        private GpuInkHwndSwapChainPresenter(
            IntPtr ownerHwnd,
            ID3D11Device device,
            ID3D11DeviceContext context)
        {
            _ownerHwnd = ownerHwnd;
            _device = device;
            _context = context;
        }

        internal static GpuInkHwndSwapChainPresenter TryCreate(
            IntPtr ownerHwnd,
            ID3D11Device device,
            ID3D11DeviceContext context)
        {
            if (ownerHwnd == IntPtr.Zero || device == null || context == null)
                return null;

            var presenter = new GpuInkHwndSwapChainPresenter(ownerHwnd, device, context);
            try
            {
                presenter.Initialize();
                return presenter;
            }
            catch (Exception ex)
            {
                presenter.LastFailure = ex.Message;
                LogHelper.WriteLogToFile(
                    $"[GpuInk] HWND D3D11 呈现器初始化失败: {ex.GetType().Name}: {ex.Message}",
                    LogHelper.LogType.Warning);
                presenter.Dispose();
                return null;
            }
        }

        private void Initialize()
        {
            if (Environment.OSVersion.Version < new Version(6, 2))
                ConfigureWindows7DwmTransparency();
            CreateCompositePipeline();
            GpuInkZoomDiagnostics.Trace("hwnd-presenter-init",
                $"outcome=ok target=0x{_ownerHwnd.ToInt64():X} " +
                $"dwmTransparency={_dwmTransparencyEnabled} instance={_instanceId}");
        }

        private void ConfigureWindows7DwmTransparency()
        {
            try
            {
                if (DwmIsCompositionEnabled(out bool enabled) != 0 || !enabled)
                    return;

                var margins = new Margins
                {
                    LeftWidth = -1,
                    RightWidth = -1,
                    TopHeight = -1,
                    BottomHeight = -1
                };
                DwmExtendFrameIntoClientArea(_ownerHwnd, ref margins);

                var blur = new DwmBlurBehind
                {
                    Flags = DwmBlurBehindEnable,
                    Enable = true
                };
                if (DwmEnableBlurBehindWindow(_ownerHwnd, ref blur) == 0)
                    _dwmTransparencyEnabled = true;
            }
            catch
            {
                _dwmTransparencyEnabled = false;
            }
        }

        private void CreateCompositePipeline()
        {
            const string shaderSource = @"
Texture2D<float4> gInkTexture : register(t0);
SamplerState gInkSampler : register(s0);

struct VSOutput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

VSOutput VSMain(uint vertexId : SV_VertexID)
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    VSOutput output;
    output.TexCoord = uv;
    output.Position = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return output;
}

float4 PSMain(VSOutput input) : SV_Target
{
    return gInkTexture.Sample(gInkSampler, input.TexCoord);
}
";

            byte[] vsBytes = Compiler.Compile(
                shaderSource, "VSMain", "GpuInkHwndComposite.hlsl", "vs_4_0").ToArray();
            byte[] psBytes = Compiler.Compile(
                shaderSource, "PSMain", "GpuInkHwndComposite.hlsl", "ps_4_0").ToArray();

            _compositeVertexShader = _device.CreateVertexShader(vsBytes);
            _compositePixelShader = _device.CreatePixelShader(psBytes);
            _compositeSampler = _device.CreateSamplerState(new SamplerDescription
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
            _compositeRasterizer = _device.CreateRasterizerState(new RasterizerDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,
                DepthClipEnable = false,
                ScissorEnable = false
            });

            var blendDesc = new Vortice.Direct3D11.BlendDescription();
            blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.One,
                DestinationBlend = Blend.InverseSourceAlpha,
                BlendOperation = Vortice.Direct3D11.BlendOperation.Add,
                SourceBlendAlpha = Blend.One,
                DestinationBlendAlpha = Blend.InverseSourceAlpha,
                BlendOperationAlpha = Vortice.Direct3D11.BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All
            };
            _premultipliedOverBlend = _device.CreateBlendState(blendDesc);
        }

        internal bool SetBackgroundColor(Color4 color)
            => SetBackground(color, 0, 1.0, 1.0);

        internal bool SetBackground(
            Color4 color,
            int pattern,
            double dpiX,
            double dpiY)
        {
            if (_disposed)
                return false;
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
            return true;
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
            return true;
        }

        internal bool EnsureSize(int pixelWidth, int pixelHeight)
        {
            if (_disposed)
                return false;
            pixelWidth = Math.Max(1, pixelWidth);
            pixelHeight = Math.Max(1, pixelHeight);
            if (IsActive
                && _surfaceWidth == pixelWidth
                && _surfaceHeight == pixelHeight)
            {
                return true;
            }

            try
            {
                ReleaseSwapChain();
                if (!TryCreateSwapChain(pixelWidth, pixelHeight, out string failure))
                {
                    LastFailure = failure;
                    return false;
                }

                _surfaceWidth = pixelWidth;
                _surfaceHeight = pixelHeight;
                _surfaceGeneration++;
                _needsFullPresent = true;
                _lastInkSource = null;
                _backgroundPatternTexture?.Dispose();
                _backgroundPatternTexture = null;
                _backgroundPatternDirty = true;
                _cachedSource = null;
                _cachedSourceSrv?.Dispose();
                _cachedSourceSrv = null;
                GpuInkZoomDiagnostics.Trace("hwnd-swapchain",
                    $"outcome=created size={pixelWidth}x{pixelHeight} " +
                    $"swapEffect={(Environment.OSVersion.Version < new Version(6, 2) ? "sequential" : "flip-sequential")} " +
                    $"target=0x{_ownerHwnd.ToInt64():X} instance={_instanceId}");
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                ReleaseSwapChain();
                GpuInkZoomDiagnostics.Warning("hwnd-swapchain",
                    $"outcome=failed size={pixelWidth}x{pixelHeight} " +
                    $"exception={ex.GetType().Name}:{ex.Message}");
                return false;
            }
        }

        private bool TryCreateSwapChain(int pixelWidth, int pixelHeight, out string failure)
        {
            failure = null;
            try
            {
                using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
                using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                using IDXGIFactory2 factory = adapter.GetParent<IDXGIFactory2>();

                bool useFlip = Environment.OSVersion.Version >= new Version(6, 2);
                var description = new SwapChainDescription1
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    BufferUsage = Usage.RenderTargetOutput,
                    BufferCount = useFlip ? 2u : 1u,
                    Scaling = Scaling.Stretch,
                    SwapEffect = useFlip ? SwapEffect.FlipSequential : SwapEffect.Sequential,
                    AlphaMode = AlphaMode.Unspecified,
                    Flags = SwapChainFlags.None
                };

                _swapChain = factory.CreateSwapChainForHwnd(
                    _device, _ownerHwnd, description, null, null);
                if (_swapChain == null)
                    throw new InvalidOperationException("CreateSwapChainForHwnd returned null");

                _backBuffer = _swapChain.GetBuffer<ID3D11Texture2D>(0);
                _backBufferRtv = _device.CreateRenderTargetView(_backBuffer);
                return true;
            }
            catch (Exception ex)
            {
                failure = ex.Message;
                ReleaseSwapChain();
                return false;
            }
        }

        internal bool Present(
            ID3D11Texture2D source,
            RawRect dirtyPx,
            bool forceFullFrame = false)
        {
            _lastPresentWasSkipped = false;
            if (!IsActive || source == null)
                return false;
            var width = source.Description.Width;
            var height = source.Description.Height;
            if (width != (uint)_surfaceWidth || height != (uint)_surfaceHeight)
                return false;
            _lastInkSource = source;
            return PresentCompositeCore(source);
        }

        internal void ClearInkSource()
        {
            _lastInkSource = null;
        }

        internal bool PresentVideoFrame(
            IntPtr sharedHandle,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight)
        {
            if (_disposed || sharedHandle == IntPtr.Zero
                || sourceWidth <= 0 || sourceHeight <= 0
                || outputWidth <= 0 || outputHeight <= 0)
            {
                return false;
            }
            try
            {
                if (!IsActive && !EnsureSize(outputWidth, outputHeight))
                    return false;
                if (!_videoSharedResources.TryGetValue(
                        sharedHandle, out SharedVideoResource resource))
                {
                    ID3D11Texture2D texture =
                        _device.OpenSharedResource<ID3D11Texture2D>(sharedHandle);
                    if (texture == null)
                        return false;
                    resource = new SharedVideoResource
                    {
                        Texture = texture,
                        Srv = _device.CreateShaderResourceView(texture)
                    };
                    _videoSharedResources[sharedHandle] = resource;
                }
                _videoSharedResource = resource;
                _videoSharedHandle = sharedHandle;
                _videoActiveSourceTexture = resource.Texture;
                _videoActiveSourceSrv = resource.Srv;
                _lastVideoSourceWidth = sourceWidth;
                _lastVideoSourceHeight = sourceHeight;
                Texture2DDescription sourceDesc = _videoActiveSourceTexture.Description;
                _videoSourceFormat = sourceDesc.Format == Format.R8G8_UNorm
                    ? GpuVideoPixelFormat.Yuy2
                    : GpuVideoPixelFormat.Bgrx32;
                _videoSourceWidth = sourceWidth;
                _videoSourceHeight = sourceHeight;
                _videoWidth = outputWidth;
                _videoHeight = outputHeight;
                _hasVideoFrame = true;
                _videoNeedsComposite = true;
                return PresentCompositeCore(_lastInkSource);
            }
            catch (Exception ex)
            {
                LastFailure = "D3D11 摄像头共享纹理打开失败: " + ex.Message;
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
            if (_disposed || buffer == IntPtr.Zero
                || sourceWidth <= 0 || sourceHeight <= 0
                || sourceStride < sourceWidth * bytesPerPixel
                || format == GpuVideoPixelFormat.Unknown
                || outputWidth <= 0 || outputHeight <= 0)
            {
                return false;
            }
            try
            {
                if (!IsActive && !EnsureSize(outputWidth, outputHeight))
                    return false;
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

                _videoSharedResource = null;
                _videoSharedHandle = IntPtr.Zero;
                _videoActiveSourceTexture = _videoDynamicTexture;
                _videoActiveSourceSrv = _videoDynamicSrv;
                _lastVideoSourceWidth = sourceWidth;
                _lastVideoSourceHeight = sourceHeight;
                _videoSourceFormat = format;
                _videoSourceWidth = sourceWidth;
                _videoSourceHeight = sourceHeight;
                _videoWidth = outputWidth;
                _videoHeight = outputHeight;
                _hasVideoFrame = true;
                _videoNeedsComposite = true;
                return PresentCompositeCore(_lastInkSource);
            }
            catch (Exception ex)
            {
                LastFailure = "D3D11 摄像头原始帧上传失败: " + ex.Message;
                return false;
            }
        }

        internal bool SetVideoVisible(bool visible)
        {
            if (_disposed)
                return false;
            if (_videoVisible != visible)
            {
                _videoVisible = visible;
                _videoNeedsComposite = true;
            }
            return true;
        }

        internal bool SetVideoTransform(Matrix3x2 physicalTransform)
        {
            if (_disposed
                || !float.IsFinite(physicalTransform.M11)
                || !float.IsFinite(physicalTransform.M12)
                || !float.IsFinite(physicalTransform.M21)
                || !float.IsFinite(physicalTransform.M22)
                || !float.IsFinite(physicalTransform.M31)
                || !float.IsFinite(physicalTransform.M32))
            {
                return false;
            }
            if (!MatrixNearlyEqual(_videoTransform, physicalTransform))
            {
                _videoTransform = physicalTransform;
                _videoNeedsComposite = true;
            }
            return true;
        }

        internal bool RefreshVideoPresentation()
        {
            if (_disposed || !_videoNeedsComposite)
                return true;
            if (!IsActive)
                return false;
            return PresentCompositeCore(_lastInkSource);
        }

        internal void ClearVideo()
        {
            if (_disposed)
                return;
            _videoVisible = false;
            _hasVideoFrame = false;
            _videoNeedsComposite = true;
            _videoSharedResource = null;
            _videoActiveSourceTexture = null;
            _videoActiveSourceSrv = null;
            _videoSharedHandle = IntPtr.Zero;
            _lastVideoSourceWidth = 0;
            _lastVideoSourceHeight = 0;
            _videoSourceWidth = 0;
            _videoSourceHeight = 0;
        }

        internal unsafe System.Windows.Media.Imaging.BitmapSource CaptureVideoFrame()
        {
            if (_videoActiveSourceTexture == null || _videoActiveSourceSrv == null
                || _lastVideoSourceWidth <= 0 || _lastVideoSourceHeight <= 0)
            {
                return null;
            }
            if (_videoSourceFormat != GpuVideoPixelFormat.Yuy2)
            {
                return CaptureTexture(
                    _videoActiveSourceTexture,
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight);
            }
            if (!EnsureVideoOutputTexture(
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight)
                || !BlitVideoFrameToOutput(
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight,
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight,
                    GpuVideoPixelFormat.Yuy2))
            {
                return null;
            }
            return CaptureTexture(
                _videoOutputTexture,
                _lastVideoSourceWidth,
                _lastVideoSourceHeight);
        }

        internal System.Windows.Media.Imaging.BitmapSource CaptureVideoOutputFrame()
        {
            if (_videoActiveSourceSrv == null
                || _videoWidth <= 0 || _videoHeight <= 0)
            {
                return null;
            }
            if (!EnsureVideoOutputTexture(_videoWidth, _videoHeight)
                || !BlitVideoFrameToOutput(
                    _lastVideoSourceWidth,
                    _lastVideoSourceHeight,
                    _videoWidth,
                    _videoHeight,
                    _videoSourceFormat))
            {
                return null;
            }
            return CaptureTexture(_videoOutputTexture, _videoWidth, _videoHeight);
        }

        private bool PresentCompositeCore(ID3D11Texture2D inkSource)
        {
            try
            {
                if (!_backgroundUsesBitmap && _backgroundPattern == 0)
                {
                    Color4 c = _backgroundColor;
                    var premultipliedBackground = new Color4(
                        c.R * c.A,
                        c.G * c.A,
                        c.B * c.A,
                        c.A);
                    _context.OMSetRenderTargets(_backBufferRtv);
                    _context.ClearRenderTargetView(_backBufferRtv, premultipliedBackground);
                }
                else
                {
                    EnsureBackgroundPatternTexture(_surfaceWidth, _surfaceHeight);
                    if (_backgroundPatternTexture == null)
                        return false;
                    _context.CopyResource(_backBuffer, _backgroundPatternTexture);
                    _context.OMSetRenderTargets(_backBufferRtv);
                }

                _context.RSSetViewport(0, 0, _surfaceWidth, _surfaceHeight);
                if (_videoVisible && _hasVideoFrame && _videoActiveSourceSrv != null)
                    DrawVideoLayerToBackBuffer();

                if (inkSource != null)
                {
                    ID3D11ShaderResourceView sourceSrv = EnsureSourceView(inkSource);
                    if (sourceSrv == null)
                        return false;
                    _context.RSSetState(_compositeRasterizer);
                    _context.IASetInputLayout(null);
                    _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                    _context.VSSetShader(_compositeVertexShader);
                    _context.PSSetShader(_compositePixelShader);
                    _context.PSSetShaderResource(0, sourceSrv);
                    _context.PSSetSampler(0, _compositeSampler);
                    _context.OMSetBlendState(_premultipliedOverBlend);
                    _context.Draw(3, 0);
                    _context.PSSetShaderResource(0, null);
                    _context.PSSetSampler(0, null);
                    _context.OMSetBlendState(null);
                }

                _context.IASetInputLayout(null);
                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                Result result = _swapChain.Present(0, PresentFlags.None);
                if (result.Failure)
                {
                    LastFailure = $"HWND Present failed: 0x{result.Code:X8}";
                    GpuInkZoomDiagnostics.Warning("hwnd-present",
                        $"outcome=failed hr=0x{result.Code:X8} size={_surfaceWidth}x{_surfaceHeight}");
                    return false;
                }
                _presentCount++;
                _needsFullPresent = false;
                _videoNeedsComposite = false;
                HudDiagnosticsRuntime.NotifyNativeWindowFrame(_ownerHwnd);
                return true;
            }
            catch (Exception ex)
            {
                LastFailure = ex.Message;
                GpuInkZoomDiagnostics.Warning("hwnd-present",
                    $"outcome=exception exception={ex.GetType().Name}:{ex.Message} " +
                    $"size={_surfaceWidth}x{_surfaceHeight}");
                return false;
            }
        }

        private ID3D11ShaderResourceView EnsureSourceView(ID3D11Texture2D source)
        {
            if (!ReferenceEquals(_cachedSource, source) || _cachedSourceSrv == null)
            {
                _cachedSourceSrv?.Dispose();
                _cachedSourceSrv = _device.CreateShaderResourceView(source);
                _cachedSource = source;
            }
            return _cachedSourceSrv;
        }

        private bool EnsureVideoOutputTexture(int width, int height)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            if (_videoOutputTexture != null
                && _videoOutputTexture.Description.Width == (uint)width
                && _videoOutputTexture.Description.Height == (uint)height)
            {
                return _videoOutputSrv != null && _videoOutputRtv != null;
            }

            _videoOutputRtv?.Dispose();
            _videoOutputSrv?.Dispose();
            _videoOutputTexture?.Dispose();
            _videoOutputRtv = null;
            _videoOutputSrv = null;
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
            _videoOutputSrv = _device.CreateShaderResourceView(_videoOutputTexture);
            return true;
        }

        private void EnsureVideoBlitResources()
        {
            if (_videoBlitVertexShader != null && _videoBlitPixelShader != null
                && _videoBlitYuy2PixelShader != null
                && _videoSampler != null && _videoRasterizer != null)
            {
                return;
            }

            const string blitSource = @"
Texture2D<float4> gBgraTexture : register(t0);
Texture2D<float2> gYuy2Texture : register(t0);
SamplerState gVideoSampler : register(s0);

struct VSOutput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

VSOutput VSMain(uint vertexId : SV_VertexID)
{
    float2 uv = float2((vertexId << 1) & 2, vertexId & 2);
    VSOutput output;
    output.TexCoord = uv;
    output.Position = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
    return output;
}

float4 PSMain(VSOutput input) : SV_Target
{
    return float4(gBgraTexture.Sample(gVideoSampler, input.TexCoord).rgb, 1.0);
}

cbuffer SourceSizeBuffer : register(b0)
{
    uint2 gSourceSize;
    uint2 gPadding;
};

float4 PSMainYuy2(VSOutput input) : SV_Target
{
    uint x = min((uint)(input.TexCoord.x * gSourceSize.x), gSourceSize.x - 1);
    uint y = min((uint)(input.TexCoord.y * gSourceSize.y), gSourceSize.y - 1);
    uint px = x & ~1u;
    float yv = gYuy2Texture.Load(int3(x, y, 0)).x;
    float uv = gYuy2Texture.Load(int3(px, y, 0)).y;
    float vv = gYuy2Texture.Load(int3(px + 1, y, 0)).y;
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
                blitSource, "VSMain", "GpuInkHwndVideoBlit.hlsl", "vs_4_0").ToArray();
            byte[] ps = Compiler.Compile(
                blitSource, "PSMain", "GpuInkHwndVideoBlit.hlsl", "ps_4_0").ToArray();
            byte[] yuy2Ps = Compiler.Compile(
                blitSource, "PSMainYuy2", "GpuInkHwndVideoBlit.hlsl", "ps_4_0").ToArray();
            _videoBlitVertexShader = _device.CreateVertexShader(vs);
            _videoBlitPixelShader = _device.CreatePixelShader(ps);
            _videoBlitYuy2PixelShader = _device.CreatePixelShader(yuy2Ps);
            _videoBlitParamBuffer ??= _device.CreateBuffer(new BufferDescription
            {
                ByteWidth = 16,
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CPUAccessFlags = CpuAccessFlags.Write,
                MiscFlags = ResourceOptionFlags.None
            });
            EnsureVideoSharedStates();
        }

        private void EnsureVideoDrawResources()
        {
            if (_videoDrawVertexShader != null && _videoDrawPixelShader != null
                && _videoDrawYuy2PixelShader != null
                && _videoTransformBuffer != null)
            {
                return;
            }

            const string drawSource = @"
cbuffer VideoTransformBuffer : register(b0)
{
    float4 gLinear;
    float4 gTranslateAndSize;
    float4 gSurfaceSize;
    float4 gSourceSize;
};

Texture2D<float4> gBgraTexture : register(t0);
Texture2D<float2> gYuy2Texture : register(t0);
SamplerState gVideoSampler : register(s0);

struct VSOutput
{
    float4 Position : SV_Position;
    float2 TexCoord : TEXCOORD0;
};

VSOutput VSMain(uint vertexId : SV_VertexID)
{
    float2 uv = float2(vertexId & 1, (vertexId >> 1) & 1);
    float2 local = uv * gTranslateAndSize.zw;
    float2 physical = float2(
        local.x * gLinear.x + local.y * gLinear.z + gTranslateAndSize.x,
        local.x * gLinear.y + local.y * gLinear.w + gTranslateAndSize.y);
    float2 ndc = float2(
        physical.x / gSurfaceSize.x * 2.0 - 1.0,
        1.0 - physical.y / gSurfaceSize.y * 2.0);
    VSOutput output;
    output.Position = float4(ndc, 0.0, 1.0);
    output.TexCoord = uv;
    return output;
}

float4 PSMain(VSOutput input) : SV_Target
{
    return float4(gBgraTexture.Sample(gVideoSampler, input.TexCoord).rgb, 1.0);
}

float4 PSMainYuy2(VSOutput input) : SV_Target
{
    uint width = (uint)gSourceSize.x;
    uint height = (uint)gSourceSize.y;
    uint x = min((uint)(input.TexCoord.x * width), width - 1);
    uint y = min((uint)(input.TexCoord.y * height), height - 1);
    uint px = x & ~1u;
    float yv = gYuy2Texture.Load(int3(x, y, 0)).x;
    float uv = gYuy2Texture.Load(int3(px, y, 0)).y;
    float vv = gYuy2Texture.Load(int3(px + 1, y, 0)).y;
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
                drawSource, "VSMain", "GpuInkHwndVideoDraw.hlsl", "vs_4_0").ToArray();
            byte[] ps = Compiler.Compile(
                drawSource, "PSMain", "GpuInkHwndVideoDraw.hlsl", "ps_4_0").ToArray();
            byte[] yuy2Ps = Compiler.Compile(
                drawSource, "PSMainYuy2", "GpuInkHwndVideoDraw.hlsl", "ps_4_0").ToArray();
            _videoDrawVertexShader = _device.CreateVertexShader(vs);
            _videoDrawPixelShader = _device.CreatePixelShader(ps);
            _videoDrawYuy2PixelShader = _device.CreatePixelShader(yuy2Ps);
            _videoTransformBuffer = _device.CreateBuffer(new BufferDescription
            {
                ByteWidth = 64,
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CPUAccessFlags = CpuAccessFlags.Write,
                MiscFlags = ResourceOptionFlags.None
            });
            EnsureVideoSharedStates();
        }

        private void EnsureVideoSharedStates()
        {
            if (_videoSampler == null)
            {
                _videoSampler = _device.CreateSamplerState(new SamplerDescription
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
            }
            if (_videoRasterizer == null)
            {
                _videoRasterizer = _device.CreateRasterizerState(
                    new RasterizerDescription
                    {
                        FillMode = FillMode.Solid,
                        CullMode = CullMode.None,
                        DepthClipEnable = false,
                        ScissorEnable = false
                    });
            }
        }

        private bool BlitVideoFrameToOutput(
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight,
            GpuVideoPixelFormat sourceFormat)
        {
            try
            {
                EnsureVideoBlitResources();
                ID3D11ShaderResourceView sourceSrv = _videoActiveSourceSrv;
                if (sourceSrv == null || _videoOutputRtv == null)
                    return false;
                _context.OMSetRenderTargets(_videoOutputRtv);
                _context.RSSetViewport(0, 0, outputWidth, outputHeight);
                _context.RSSetState(_videoRasterizer);
                _context.IASetInputLayout(null);
                _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
                _context.VSSetShader(_videoBlitVertexShader);
                _context.PSSetShader(
                    sourceFormat == GpuVideoPixelFormat.Yuy2
                        ? _videoBlitYuy2PixelShader
                        : _videoBlitPixelShader);
                _context.PSSetShaderResource(0, sourceSrv);
                if (sourceFormat == GpuVideoPixelFormat.Yuy2)
                {
                    var constants = new[] { sourceWidth, sourceHeight, 0, 0 };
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
                    _context.PSSetConstantBuffer(0, _videoBlitParamBuffer);
                }
                else
                {
                    _context.PSSetSampler(0, _videoSampler);
                }
                _context.OMSetBlendState(null);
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

        private void DrawVideoLayerToBackBuffer()
        {
            EnsureVideoDrawResources();
            float sx = _videoSourceWidth > 0 && _videoWidth > 0
                ? (float)_videoWidth / _videoSourceWidth
                : 1f;
            float sy = _videoSourceHeight > 0 && _videoHeight > 0
                ? (float)_videoHeight / _videoSourceHeight
                : 1f;
            var constants = new float[16]
            {
                _videoTransform.M11 * sx,
                _videoTransform.M12 * sx,
                _videoTransform.M21 * sy,
                _videoTransform.M22 * sy,
                _videoTransform.M31,
                _videoTransform.M32,
                _videoSourceWidth,
                _videoSourceHeight,
                _surfaceWidth,
                _surfaceHeight,
                0f,
                0f,
                _videoSourceWidth,
                _videoSourceHeight,
                0f,
                0f
            };
            var mapped = _context.Map(
                _videoTransformBuffer, 0, MapMode.WriteDiscard);
            try
            {
                Marshal.Copy(constants, 0, mapped.DataPointer, constants.Length);
            }
            finally
            {
                _context.Unmap(_videoTransformBuffer, 0);
            }

            _context.RSSetState(_videoRasterizer);
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleStrip);
            _context.VSSetShader(_videoDrawVertexShader);
            _context.VSSetConstantBuffer(0, _videoTransformBuffer);
            bool yuy2 = _videoSourceFormat == GpuVideoPixelFormat.Yuy2;
            _context.PSSetShader(yuy2 ? _videoDrawYuy2PixelShader : _videoDrawPixelShader);
            _context.PSSetShaderResource(0, _videoActiveSourceSrv);
            if (yuy2)
                _context.PSSetConstantBuffer(0, _videoTransformBuffer);
            else
                _context.PSSetSampler(0, _videoSampler);
            _context.OMSetBlendState(null);
            _context.Draw(4, 0);
            _context.VSSetConstantBuffer(0, null);
            _context.PSSetConstantBuffer(0, null);
            _context.PSSetShaderResource(0, null);
            _context.PSSetSampler(0, null);
        }

        private System.Windows.Media.Imaging.BitmapSource CaptureTexture(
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
                    _videoReadbackStaging = _device.CreateTexture2D(
                        new Texture2DDescription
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
                var mapped = _context.Map(
                    _videoReadbackStaging, 0, MapMode.Read);
                try
                {
                    int stride = captureWidth * 4;
                    var pixels = new byte[stride * captureHeight];
                    for (int y = 0; y < captureHeight; y++)
                    {
                        Marshal.Copy(
                            IntPtr.Add(
                                mapped.DataPointer,
                                checked((int)(y * mapped.RowPitch))),
                            pixels,
                            y * stride,
                            stride);
                    }
                    var bitmap =
                        System.Windows.Media.Imaging.BitmapSource.Create(
                            captureWidth,
                            captureHeight,
                            96,
                            96,
                            System.Windows.Media.PixelFormats.Bgra32,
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

        private static bool MatrixNearlyEqual(Matrix3x2 a, Matrix3x2 b)
            => Math.Abs(a.M11 - b.M11) < 0.00001f
               && Math.Abs(a.M12 - b.M12) < 0.00001f
               && Math.Abs(a.M21 - b.M21) < 0.00001f
               && Math.Abs(a.M22 - b.M22) < 0.00001f
               && Math.Abs(a.M31 - b.M31) < 0.01f
               && Math.Abs(a.M32 - b.M32) < 0.01f;

        private void ReleaseSwapChain()
        {
            _backgroundPatternTexture?.Dispose();
            _backgroundPatternTexture = null;
            _backgroundPatternDirty = true;
            _backBufferRtv?.Dispose();
            _backBufferRtv = null;
            _backBuffer?.Dispose();
            _backBuffer = null;
            _swapChain?.Dispose();
            _swapChain = null;
            _surfaceWidth = 0;
            _surfaceHeight = 0;
        }

        public void Dispose()
        {
            if (_disposed)
                return;
            _disposed = true;
            foreach (SharedVideoResource resource in _videoSharedResources.Values)
                resource.Dispose();
            _videoSharedResources.Clear();
            _videoSharedResource = null;
            _videoSharedHandle = IntPtr.Zero;
            _videoDynamicSrv?.Dispose();
            _videoDynamicSrv = null;
            _videoDynamicTexture?.Dispose();
            _videoDynamicTexture = null;
            _videoActiveSourceTexture = null;
            _videoActiveSourceSrv = null;
            _videoReadbackStaging?.Dispose();
            _videoReadbackStaging = null;
            _videoOutputRtv?.Dispose();
            _videoOutputRtv = null;
            _videoOutputSrv?.Dispose();
            _videoOutputSrv = null;
            _videoOutputTexture?.Dispose();
            _videoOutputTexture = null;
            _videoTransformBuffer?.Dispose();
            _videoTransformBuffer = null;
            _videoRasterizer?.Dispose();
            _videoRasterizer = null;
            _videoSampler?.Dispose();
            _videoSampler = null;
            _videoDrawPixelShader?.Dispose();
            _videoDrawPixelShader = null;
            _videoDrawYuy2PixelShader?.Dispose();
            _videoDrawYuy2PixelShader = null;
            _videoDrawVertexShader?.Dispose();
            _videoDrawVertexShader = null;
            _videoBlitPixelShader?.Dispose();
            _videoBlitPixelShader = null;
            _videoBlitYuy2PixelShader?.Dispose();
            _videoBlitYuy2PixelShader = null;
            _videoBlitParamBuffer?.Dispose();
            _videoBlitParamBuffer = null;
            _videoBlitVertexShader?.Dispose();
            _videoBlitVertexShader = null;
            _videoDynamicFormat = GpuVideoPixelFormat.Unknown;
            _videoSourceFormat = GpuVideoPixelFormat.Bgrx32;
            ReleaseSwapChain();
            _cachedSourceSrv?.Dispose();
            _cachedSourceSrv = null;
            _cachedSource = null;
            _premultipliedOverBlend?.Dispose();
            _compositeRasterizer?.Dispose();
            _compositeSampler?.Dispose();
            _compositePixelShader?.Dispose();
            _compositeVertexShader?.Dispose();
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
                _backgroundPatternTexture?.Dispose();
                _backgroundPatternTexture = null;
            }
            finally
            {
                staging?.Dispose();
            }
        }

        private const int DwmBlurBehindEnable = 1;

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins
        {
            public int LeftWidth;
            public int RightWidth;
            public int TopHeight;
            public int BottomHeight;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DwmBlurBehind
        {
            public int Flags;
            [MarshalAs(UnmanagedType.Bool)]
            public bool Enable;
            public IntPtr BlurRegion;
            [MarshalAs(UnmanagedType.Bool)]
            public bool TransitionOnMaximized;
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmIsCompositionEnabled(
            [MarshalAs(UnmanagedType.Bool)] out bool enabled);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(
            IntPtr hwnd,
            ref Margins margins);

        [DllImport("dwmapi.dll")]
        private static extern int DwmEnableBlurBehindWindow(
            IntPtr hwnd,
            ref DwmBlurBehind blurBehind);
    }
}
