using Ink_Canvas.Helpers;
using SharpGen.Runtime;
using System;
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

            try
            {
                var width = source.Description.Width;
                var height = source.Description.Height;
                if (width != (uint)_surfaceWidth || height != (uint)_surfaceHeight)
                    return false;

                ID3D11ShaderResourceView sourceSrv = EnsureSourceView(source);
                if (sourceSrv == null)
                    return false;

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
