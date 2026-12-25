// GpuInkD3D11Engine.cs
// GPU ink rendering architecture (per-stroke coverage union with MAX blend,
// premultiplied resolve to L2 surface, dynamic StructuredBuffer ring upload)
// ported and adapted from Inkeys (https://github.com/Alan-CRL/Inkeys):
//   - Inkeys/Drawing/Draw3/Draw3.Renderer.cpp
//   - Inkeys/Drawing/Draw3/Draw3.RendererPrimitives.cpp
// Copyright (c) 2023-2026 AlanCRL Studio. Licensed under GPL-3.0.
// Adapted to C# / Vortice.Direct3D11 + D3D9Ex D3DImage interop for InkCanvasForClass.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Ink;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Ink_Canvas.Helpers;
using SharpGen.Runtime;
using Vortice;
using Vortice.Direct2D1;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using AlphaMode = Vortice.DCommon.AlphaMode;
using Blend = Vortice.Direct3D11.Blend;
using D2DPixelFormat = Vortice.DCommon.PixelFormat;
using D3D11BlendDescription = Vortice.Direct3D11.BlendDescription;
using D3D11BlendOperation = Vortice.Direct3D11.BlendOperation;
using FeatureLevel = Vortice.Direct3D.FeatureLevel;
using FillMode = Vortice.Direct3D11.FillMode;
using Filter = Vortice.Direct3D11.Filter;
using WpfRect = System.Windows.Rect;

namespace Ink_Canvas.Ink.Gpu
{
    internal sealed class GpuInkD3D11Engine : IDisposable
    {
        private const int MaxPointCapacity = 65536; // 1 MB StructuredBuffer<GpuInkPoint>
        private const int MaxTextureDimension = 8192;
        private const int LodSegmentThreshold = 40_000;
        private const int PreviewSegmentBudget = 48_000;
        private const int SceneLodCount = 6;
        private static readonly float[] PreviewLodTolerances = { 0.5f, 1f, 2f, 4f, 8f };
        private const int ProbePatchSize = 16;
        private const int ProbePatchCount = 4;
        private const int ProbeAlphaThreshold = 8;
        private const string VsResourceName = "InkCanvas.GpuInk.VS.cso";
        private const string PsResourceName = "InkCanvas.GpuInk.PS.cso";
        private const string VsSm4ResourceName = "InkCanvas.GpuInk.VS.sm4.cso";
        private const string PsSm4ResourceName = "InkCanvas.GpuInk.PS.sm4.cso";
        private const string VsSm4TypedResourceName = "InkCanvas.GpuInk.VS.sm4.typed.cso";

        private struct SceneRun
        {
            public bool IsBatched;
            public int StrokeIndex;
            public readonly int[] LodOffsets;
            public readonly int[] LodCounts;

            public SceneRun(int lodCount)
            {
                IsBatched = false;
                StrokeIndex = -1;
                LodOffsets = new int[lodCount];
                LodCounts = new int[lodCount];
            }
        }

        private sealed class SnapshotD3DImage : D3DImage
        {
            internal BitmapSource CaptureBackBufferSnapshot() => CopyBackBuffer();
        }

        private static readonly FeatureLevel[] SupportedFeatureLevels =
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0,
            FeatureLevel.Level_10_1,
            FeatureLevel.Level_10_0
        };

        /// <summary>
        /// 仅供测试：覆盖 D3D11CreateDevice 请求的特性级别列表（例如只请求 Level_10_0 来验证 SM 4.0 着色器）。
        /// </summary>
        internal static FeatureLevel[] FeatureLevelsOverride { get; set; }

        /// <summary>
        /// 强制走 Typed Buffer（Buffer&lt;float4&gt; / Buffer&lt;uint4&gt;）回退路径。
        /// 默认仅在 FL 10.x 驱动不支持 SM 4.0 StructuredBuffer 时自动开启，
        /// 也可通过环境变量 INKCANVAS_GPU_INK_TYPED_BUFFER=1 或测试显式开启。
        /// </summary>
        internal static bool ForceTypedBuffers { get; set; } =
            Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_TYPED_BUFFER") == "1";

        private ID3D11Device _device;
        private ID3D11DeviceContext _context;
        private ID3D11VertexShader _vertexShader;
        private ID3D11PixelShader _pixelShader;
        private ID3D11Buffer _constantBuffer;
        private ID3D11Buffer _pointBuffer;
        private ID3D11ShaderResourceView _pointSrv;
        private ID3D11BlendState _opaqueBlendState;
        private ID3D11BlendState _coverageMaxBlendState;
        private ID3D11BlendState _premultipliedOverBlendState;
        private ID3D11RasterizerState _scissorRasterState;
        private ID3D11RasterizerState _noScissorRasterState;
        private ID3D11DepthStencilState _depthStencilState;
        private ID3D11Query _eventQuery;

        private bool _isHardware;
        private bool _useTypedBuffers;
        private bool _useSm4Shaders;
        private bool _supportsMapNoOverwriteOnDynamicBufferSrv;
        private int _bufferHead;
        private bool _isHealthy;
        private bool _deviceLostRecoveryAttempted;
        private bool _disposed;
        private bool _batchingDisabled;
        private bool _d3d9BridgeFailed;
        private bool _presentNeedsFullBlit;
        private bool _batchedPathVerified;
        private bool _singleStrokePathVerified;
        private bool _needsFullRedrawAfterRecovery;
        private string _lastFailureReason;
        private ID3D11Texture2D _probeTexture;

        internal static string LastCreateFailureReason { get; private set; }
        internal string LastFailureReason => _lastFailureReason;
        internal bool IsBatchingDisabled => _batchingDisabled;
        internal bool IsD3D9BridgeFailed => _d3d9BridgeFailed;
        internal bool DeviceLostRecovered => _deviceLostRecoveryAttempted && IsHealthy;
        internal int SceneSegmentCount => _sceneTotalSegmentsLod0;
        internal int SceneSourceSegmentCount => _sceneSourceSegments;
        internal int PreviewSceneSegmentCount => _sceneSegCounts[SceneLodCount - 1];

        internal bool ConsumeNeedsFullRedraw()
        {
            bool needed = _needsFullRedrawAfterRecovery;
            _needsFullRedrawAfterRecovery = false;
            return needed;
        }

        // Persistent VRAM scene cache for zero-upload batched pan/zoom/rotate rendering.
        private long _cachedSceneVersion = -1;
        private ID3D11Buffer _scenePointBuffer;
        private ID3D11ShaderResourceView _scenePointSrv;
        private readonly ID3D11Buffer[] _sceneSegBuffers = new ID3D11Buffer[SceneLodCount];
        private readonly ID3D11ShaderResourceView[] _sceneSegSrvs = new ID3D11ShaderResourceView[SceneLodCount];
        private readonly int[] _sceneSegCounts = new int[SceneLodCount];
        private List<SceneRun> _sceneRuns;
        private List<SceneRun> _previewRuns;
        private int _sceneTotalSegmentsLod0;
        private int _sceneSourceSegments;
        private long _sceneCacheBuildCount;
        private long _zoomDiagRenderSequence;
        private long _zoomDiagPreviewRenderSequence;
        internal long SceneCacheBuildCount => _sceneCacheBuildCount;

        // Double-buffered L2 target:
        // _l2WorkTexture is the private offscreen target where all clears/draws happen.
        // _l2PresentTexture is shared with D3D9Ex/D3DImage and updated via atomic blit inside Lock/Unlock
        // so DWM never samples a cleared or half-rendered frame.
        private int _pixelWidth;
        private int _pixelHeight;
        private ID3D11Texture2D _l2WorkTexture;
        private ID3D11RenderTargetView _l2WorkRtv;
        private ID3D11Texture2D _l2PresentTexture;
        private ID3D11Texture2D _coverageTexture;
        private ID3D11RenderTargetView _coverageRtv;
        private ID3D11ShaderResourceView _coverageSrv;
        private ID3D11Texture2D _stagingTexture;

        // Presentation: D3D9Ex -> D3DImage (primary), WriteableBitmap (fallback)
        private D3D9ExSharedSurfaceBridge _d3d9Bridge;
        private D3DImage _d3dImage;
        private bool _usingD3DImage;
        private WriteableBitmap _writeableBitmap;

        // Lazy Direct2D1 fallback for FilledGlyphStroke / custom Stroke subclasses
        private ID2D1Factory _d2dFactory;
        private ID2D1RenderTarget _d2dL2Target;

        public bool IsHealthy => !_disposed && _isHealthy;
        public bool IsHardware => _isHardware;
        internal bool UsingTypedBuffers => _useTypedBuffers;
        public bool UsingD3DImage => _usingD3DImage && _d3dImage != null;
        public int PixelWidth => _pixelWidth;
        public int PixelHeight => _pixelHeight;
        internal bool HasSceneCache => _sceneRuns != null;
        public ImageSource OutputImageSource => _usingD3DImage && _d3dImage != null
            ? (ImageSource)_d3dImage
            : _writeableBitmap;
        public D3DImage SharedD3DImage => _d3dImage;
        internal string DeviceSummary => _device == null
            ? "none"
            : $"{(_isHardware ? "hw" : "warp")} {_device.FeatureLevel} SM{(_useSm4Shaders ? "4.0" : "5.0")}{(_useTypedBuffers ? "(Typed)" : string.Empty)}";

        internal string DescribeHudStatus(int cachedStrokeCount, bool hasPreviewTransform)
        {
            if (!IsHealthy)
            {
                return string.IsNullOrWhiteSpace(_lastFailureReason)
                    ? "故障 · 已回退 WPF"
                    : $"故障({_lastFailureReason}) · 已回退 WPF";
            }

            string hwText = _isHardware ? "硬件" : "WARP";
            string flText = _device == null
                ? "--"
                : _device.FeatureLevel.ToString().Replace("Level_", string.Empty);
            string smText = (_useSm4Shaders ? "SM4.0" : "SM5.0") + (_useTypedBuffers ? "(Typed)" : string.Empty);
            string presentText = UsingD3DImage
                ? "D3DImage"
                : _d3d9BridgeFailed
                    ? "WriteableBitmap(D3D9Ex回退)"
                    : PreferWriteableBitmapPresent
                        ? "WriteableBitmap(Win7/偏好)"
                        : "WriteableBitmap";
            string batchText = _batchingDisabled
                ? "逐笔(批量降级)"
                : HasSceneCache
                    ? $"批量(缓存 {_sceneTotalSegmentsLod0}段)"
                    : "批量";
            string surfaceText = _pixelWidth > 0 && _pixelHeight > 0
                ? $"{_pixelWidth}×{_pixelHeight}"
                : "表面空闲已释放";

            string status = $"已启用 · D3D11 {hwText} {flText} {smText} · {presentText} · {batchText} · {surfaceText} · {cachedStrokeCount}笔";
            if (hasPreviewTransform)
                status += " · 预览变换";
            if (DeviceLostRecovered)
                status += " · 设备已恢复";
            return status;
        }

        /// <summary>
        /// 缺少硬件 D3D11 设备时，是否允许退回 WARP 软件光栅化。
        /// 默认关闭：WARP 没有 D3D9Ex/D3DImage 直通，每帧都要把整块位图回读再交给 WPF，
        /// 在老显卡上比 WPF 自带的 InkPresenter 更慢，画面会长时间空白。
        /// 仅供排查问题时用环境变量 INKCANVAS_GPU_INK_ALLOW_WARP=1 或校准测试临时打开。
        /// </summary>
        internal static bool AllowSoftwareRasterizer { get; set; } =
            Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_ALLOW_WARP") == "1";

        /// <summary>
        /// 呈现路径偏好。Windows 7 上 D3D9Ex/D3DImage 共享表面在窗口尺寸、全屏状态变化后容易失效，
        /// 而且失效时不一定会触发 IsFrontBufferAvailable 翻转，画面会直接空掉。
        /// 因此 Windows 7 默认改用 WriteableBitmap（只回读脏矩形，代价很小），
        /// 其他系统默认仍走 D3DImage。环境变量 INKCANVAS_GPU_INK_PRESENT=d3dimage|bitmap 可强制指定。
        /// </summary>
        internal static bool PreferWriteableBitmapPresent { get; set; } = ResolvePreferWriteableBitmapPresent();

        private static bool ResolvePreferWriteableBitmapPresent()
        {
            try
            {
                string mode = Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_PRESENT");
                if (string.Equals(mode, "d3dimage", StringComparison.OrdinalIgnoreCase)) return false;
                if (string.Equals(mode, "bitmap", StringComparison.OrdinalIgnoreCase)) return true;
                Version os = Environment.OSVersion.Version;
                return os.Major == 6 && os.Minor == 1;
            }
            catch
            {
                return false;
            }
        }

        public static GpuInkD3D11Engine TryCreate()
        {
            LastCreateFailureReason = null;
            var engine = new GpuInkD3D11Engine();
            try
            {
                if (!engine.Initialize())
                {
                    if (string.IsNullOrWhiteSpace(LastCreateFailureReason))
                        LastCreateFailureReason = engine._lastFailureReason ?? "D3D11 初始化失败";
                    engine.Dispose();
                    return null;
                }
                return engine;
            }
            catch (Exception ex)
            {
                LastCreateFailureReason = ex.Message;
                LogHelper.WriteLogToFile($"[GpuInk] D3D11 初始化异常: {ex.Message}", LogHelper.LogType.Warning);
                engine.Dispose();
                return null;
            }
        }

        private bool Initialize() => Initialize(preserveD3D9Failure: false);

        private bool Initialize(bool preserveD3D9Failure)
        {
            _batchedPathVerified = false;
            _singleStrokePathVerified = false;
            if (!TryCreateDevice(DriverType.Hardware, out _device, out _context))
            {
                // 没有任何可用的硬件 D3D11 设备时，退回 WARP 只是把光栅化搬到 CPU，
                // 还要每帧回读位图再交给 WPF，比 WPF 自带的 InkPresenter 更慢，
                // 画面会长时间空白，所以默认不启用。
                LogHelper.WriteLogToFile("[GpuInk] 没有可用的硬件 D3D11 (Feature Level 10_0+) 设备，不启用 GPU 墨迹渲染器", LogHelper.LogType.Warning);
                if (!AllowSoftwareRasterizer)
                {
                    _lastFailureReason = "无硬件 D3D11 设备";
                    LastCreateFailureReason = _lastFailureReason;
                    return false;
                }
                LogHelper.WriteLogToFile("[GpuInk] INKCANVAS_GPU_INK_ALLOW_WARP=1，强制使用 WARP 软件光栅化（仅供排查）", LogHelper.LogType.Warning);
                if (!TryCreateDevice(DriverType.Warp, out _device, out _context))
                {
                    _lastFailureReason = "WARP 设备创建失败";
                    LastCreateFailureReason = _lastFailureReason;
                    return false;
                }
                _isHardware = false;
            }
            else
            {
                _isHardware = true;
            }

            // Shader Model 5.0 字节码只能运行在 Feature Level 11_0 及以上；
            // Feature Level 10_0/10_1 设备优先用 SM 4.0 StructuredBuffer 变体；
            // 若驱动不支持 SM 4.x 结构化缓冲区，则自动回退到所有 FL 10.0 必选的 Typed Buffer (Buffer<float4>/Buffer<uint4>)。
            bool deviceBelowFl11 = _device.FeatureLevel < FeatureLevel.Level_11_0;
            bool fallbackToTyped = deviceBelowFl11 && !SupportsStructuredBuffersViaShader4X();
            _useTypedBuffers = ForceTypedBuffers || fallbackToTyped;
            _useSm4Shaders = deviceBelowFl11 || _useTypedBuffers;

            if (fallbackToTyped)
            {
                LogHelper.WriteLogToFile("[GpuInk] Feature Level 10.x 设备不支持 SM4.0 结构化缓冲区，自动回退到 Typed Buffer (Buffer<float4>/Buffer<uint4>)", LogHelper.LogType.Info);
            }
            else if (ForceTypedBuffers)
            {
                LogHelper.WriteLogToFile("[GpuInk] 已强制启用 Typed Buffer 回退路径 (INKCANVAS_GPU_INK_TYPED_BUFFER=1)", LogHelper.LogType.Info);
            }

            byte[] vsBytes = LoadEmbeddedResource(_useTypedBuffers
                ? VsSm4TypedResourceName
                : (_useSm4Shaders ? VsSm4ResourceName : VsResourceName));
            byte[] psBytes = LoadEmbeddedResource(_useSm4Shaders ? PsSm4ResourceName : PsResourceName);
            if (vsBytes == null || psBytes == null)
            {
                _lastFailureReason = "着色器字节码缺失";
                LastCreateFailureReason = _lastFailureReason;
                LogHelper.WriteLogToFile("[GpuInk] 找不到内嵌着色器字节码资源", LogHelper.LogType.Warning);
                return false;
            }

            LogHelper.WriteLogToFile(
                $"[GpuInk] D3D11 设备就绪: {(_isHardware ? "硬件" : "WARP 软件光栅化")}, FeatureLevel={_device.FeatureLevel}, 着色器=SM{(_useSm4Shaders ? "4.0" : "5.0")}{(_useTypedBuffers ? "(Typed)" : string.Empty)}",
                LogHelper.LogType.Info);

            try
            {
                _supportsMapNoOverwriteOnDynamicBufferSrv = _device.CheckFeatureOptions().MapNoOverwriteOnDynamicBufferSRV;
            }
            catch
            {
                _supportsMapNoOverwriteOnDynamicBufferSrv = false;
            }

            _vertexShader = _device.CreateVertexShader(vsBytes);
            _pixelShader = _device.CreatePixelShader(psBytes);

            int cbSize = Unsafe.SizeOf<GpuInkDrawConstants>();
            _constantBuffer = _device.CreateBuffer(new BufferDescription
            {
                ByteWidth = (uint)cbSize,
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CPUAccessFlags = CpuAccessFlags.Write
            });

            int pointStride = Unsafe.SizeOf<GpuInkPoint>();
            _pointBuffer = _device.CreateBuffer(new BufferDescription
            {
                ByteWidth = (uint)(MaxPointCapacity * pointStride),
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.Write,
                MiscFlags = _useTypedBuffers ? ResourceOptionFlags.None : ResourceOptionFlags.BufferStructured,
                StructureByteStride = _useTypedBuffers ? 0u : (uint)pointStride
            });

            _pointSrv = _device.CreateShaderResourceView(_pointBuffer, new ShaderResourceViewDescription
            {
                Format = _useTypedBuffers ? Format.R32G32B32A32_Float : Format.Unknown,
                ViewDimension = ShaderResourceViewDimension.Buffer,
                Buffer = new BufferShaderResourceView
                {
                    FirstElement = 0,
                    NumElements = MaxPointCapacity
                }
            });

            // Opaque blend (for clears)
            var blendDesc = new D3D11BlendDescription();
            blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = false,
                RenderTargetWriteMask = ColorWriteEnable.All
            };
            _opaqueBlendState = _device.CreateBlendState(blendDesc);

            // Coverage MAX blend for R8_UNORM (same concept as Inkeys strokeOperatorBlendState)
            blendDesc = new D3D11BlendDescription();
            blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.One,
                DestinationBlend = Blend.One,
                BlendOperation = D3D11BlendOperation.Max,
                SourceBlendAlpha = Blend.One,
                DestinationBlendAlpha = Blend.One,
                BlendOperationAlpha = D3D11BlendOperation.Max,
                RenderTargetWriteMask = ColorWriteEnable.Red
            };
            _coverageMaxBlendState = _device.CreateBlendState(blendDesc);

            // Premultiplied source-over onto L2 BGRA8
            blendDesc = new D3D11BlendDescription();
            blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.One,
                DestinationBlend = Blend.InverseSourceAlpha,
                BlendOperation = D3D11BlendOperation.Add,
                SourceBlendAlpha = Blend.One,
                DestinationBlendAlpha = Blend.InverseSourceAlpha,
                BlendOperationAlpha = D3D11BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All
            };
            _premultipliedOverBlendState = _device.CreateBlendState(blendDesc);

            _scissorRasterState = _device.CreateRasterizerState(new RasterizerDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,
                DepthClipEnable = true,
                ScissorEnable = true
            });

            _noScissorRasterState = _device.CreateRasterizerState(new RasterizerDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,
                DepthClipEnable = true,
                ScissorEnable = false
            });

            _depthStencilState = _device.CreateDepthStencilState(new DepthStencilDescription
            {
                DepthEnable = false,
                StencilEnable = false
            });

            _eventQuery = _device.CreateQuery(new QueryDescription { QueryType = QueryType.Event });

            if (!preserveD3D9Failure)
                _d3d9BridgeFailed = false;
            _presentNeedsFullBlit = true;
            if (_isHardware && !PreferWriteableBitmapPresent && !_d3d9BridgeFailed)
            {
                _d3d9Bridge = D3D9ExSharedSurfaceBridge.TryCreate();
                if (_d3d9Bridge != null)
                {
                    _d3dImage ??= new SnapshotD3DImage();
                    _usingD3DImage = true;
                }
            }
            else if (_isHardware && PreferWriteableBitmapPresent)
            {
                LogHelper.WriteLogToFile("[GpuInk] 当前系统默认使用 WriteableBitmap 呈现路径（Windows 7 或 INKCANVAS_GPU_INK_PRESENT=bitmap）", LogHelper.LogType.Info);
            }
            else if (_isHardware && _d3d9BridgeFailed)
            {
                LogHelper.WriteLogToFile("[GpuInk] 设备恢复后保持 WriteableBitmap 呈现路径（先前 D3D9Ex 共享表面已不可用）", LogHelper.LogType.Info);
            }

            _bufferHead = 0;
            _isHealthy = true;
            return true;
        }

        private static bool TryCreateDevice(DriverType driverType, out ID3D11Device device, out ID3D11DeviceContext context)
        {
            device = null;
            context = null;
            Result hr = D3D11.D3D11CreateDevice(
                null,
                driverType,
                DeviceCreationFlags.BgraSupport,
                FeatureLevelsOverride ?? SupportedFeatureLevels,
                out device,
                out _,
                out context);
            if (hr.Success && device != null && context != null)
                return true;

            LogHelper.WriteLogToFile($"[GpuInk] D3D11CreateDevice({driverType}) 失败: HRESULT=0x{hr.Code:X8}", LogHelper.LogType.Warning);
            context?.Dispose();
            device?.Dispose();
            context = null;
            device = null;
            return false;
        }

        /// <summary>
        /// Feature Level 10.x 设备用 SM 4.0 着色器读 StructuredBuffer 属于可选能力，
        /// 由驱动通过 D3D11_FEATURE_D3D10_X_HARDWARE_OPTIONS 报告；不支持时不要启用 GPU 墨迹渲染器，
        /// 否则着色器能建起来但绘制结果为空。
        /// </summary>
        private bool SupportsStructuredBuffersViaShader4X()
        {
            try
            {
                Vortice.Direct3D11.FeatureDataD3D10XHardwareOptions options =
                    _device.CheckFeatureSupport<Vortice.Direct3D11.FeatureDataD3D10XHardwareOptions>(
                        Vortice.Direct3D11.Feature.D3D10XHardwareOptions);
                return options.ComputeShadersPlusRawAndStructuredBuffersViaShader4X;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] 查询 D3D10.x 硬件选项失败: {ex.Message}", LogHelper.LogType.Warning);
                return false;
            }
        }

        public bool EnsureSurfaceSize(int pixelWidth, int pixelHeight)
        {
            if (!IsHealthy) return false;
            pixelWidth = Math.Clamp(pixelWidth, 1, MaxTextureDimension);
            pixelHeight = Math.Clamp(pixelHeight, 1, MaxTextureDimension);

            if (pixelWidth == _pixelWidth && pixelHeight == _pixelHeight && _l2WorkTexture != null && _coverageTexture != null)
                return true;

            try
            {
                ReleaseSizeDependentResources();
                _batchedPathVerified = false;
                _singleStrokePathVerified = false;
                _pixelWidth = pixelWidth;
                _pixelHeight = pixelHeight;

                bool tryShared = _isHardware && !PreferWriteableBitmapPresent && !_d3d9BridgeFailed
                    && _d3d9Bridge != null && _d3d9Bridge.IsAvailable && _d3dImage != null;
                _l2WorkTexture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                    MiscFlags = ResourceOptionFlags.None
                });
                _l2WorkRtv = _device.CreateRenderTargetView(_l2WorkTexture);

                _coverageTexture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.R8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                _coverageRtv = _device.CreateRenderTargetView(_coverageTexture);
                _coverageSrv = _device.CreateShaderResourceView(_coverageTexture);

                _usingD3DImage = false;
                if (tryShared)
                {
                    try
                    {
                        _l2PresentTexture = _device.CreateTexture2D(new Texture2DDescription
                        {
                            Width = (uint)pixelWidth,
                            Height = (uint)pixelHeight,
                            MipLevels = 1,
                            ArraySize = 1,
                            Format = Format.B8G8R8A8_UNorm,
                            SampleDescription = new SampleDescription(1, 0),
                            Usage = ResourceUsage.Default,
                            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
                            MiscFlags = ResourceOptionFlags.Shared
                        });
                        using (var presentRtv = _device.CreateRenderTargetView(_l2PresentTexture))
                        {
                            _context.ClearRenderTargetView(presentRtv, new Color4(0f, 0f, 0f, 0f));
                        }
                        using var dxgiResource = _l2PresentTexture.QueryInterface<IDXGIResource>();
                        IntPtr sharedHandle = dxgiResource.SharedHandle;
                        if (sharedHandle != IntPtr.Zero &&
                            _d3d9Bridge.OpenSharedTexture(pixelWidth, pixelHeight, sharedHandle, out IntPtr surfacePtr))
                        {
                            _d3dImage.Lock();
                            try
                            {
                                _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surfacePtr, enableSoftwareFallback: true);
                            }
                            finally
                            {
                                _d3dImage.Unlock();
                            }
                            _usingD3DImage = true;
                        }
                        else
                        {
                            _l2PresentTexture.Dispose();
                            _l2PresentTexture = null;
                        }
                    }
                    catch (Exception ex)
                    {
                        LogHelper.WriteLogToFile($"[GpuInk] D3D9Ex 共享表面创建失败，回退 WriteableBitmap: {ex.Message}", LogHelper.LogType.Warning);
                        _d3d9Bridge.ReleaseSharedSurface();
                        _l2PresentTexture?.Dispose();
                        _l2PresentTexture = null;
                    }
                }

                if (!_usingD3DImage)
                {
                    EnsureWriteableBitmapAndStaging(pixelWidth, pixelHeight);
                }

                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] 表面尺寸调整失败 ({pixelWidth}x{pixelHeight}): {ex.Message}", LogHelper.LogType.Warning);
                return HandleDeviceFailure();
            }
        }

        public bool RebindD3DImageBackBuffer()
        {
            if (!_isHardware || PreferWriteableBitmapPresent || _d3d9BridgeFailed
                || _d3d9Bridge == null || !_d3d9Bridge.IsAvailable || _d3dImage == null || _l2PresentTexture == null)
                return false;
            try
            {
                IntPtr surfacePtr = _d3d9Bridge.SurfacePointer;
                if (surfacePtr == IntPtr.Zero)
                {
                    using var dxgiResource = _l2PresentTexture.QueryInterface<IDXGIResource>();
                    if (!_d3d9Bridge.OpenSharedTexture(_pixelWidth, _pixelHeight, dxgiResource.SharedHandle, out surfacePtr))
                    {
                        LogHelper.WriteLogToFile("[GpuInk] 重新打开 D3D9Ex 共享表面失败，改用 WriteableBitmap 呈现", LogHelper.LogType.Warning);
                        FallbackToWriteableBitmap();
                        return false;
                    }
                }
                _d3dImage.Lock();
                try
                {
                    if (_l2WorkTexture != null)
                        _context.CopyResource(_l2PresentTexture, _l2WorkTexture);
                    _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surfacePtr, enableSoftwareFallback: true);
                }
                finally
                {
                    _d3dImage.Unlock();
                }
                _usingD3DImage = true;
                _stagingTexture?.Dispose();
                _stagingTexture = null;
                _writeableBitmap = null;
                _presentNeedsFullBlit = true;
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] 重新绑定 D3DImage 后备缓冲失败，改用 WriteableBitmap 呈现: {ex.Message}", LogHelper.LogType.Warning);
                _usingD3DImage = false;
                EnsureWriteableBitmapAndStaging(_pixelWidth, _pixelHeight);
                return false;
            }
        }

        public void FallbackToWriteableBitmap()
        {
            _usingD3DImage = false;
            _presentNeedsFullBlit = true;
            DetachD3DImageBackBuffer();
            if (_pixelWidth > 0 && _pixelHeight > 0)
                EnsureWriteableBitmapAndStaging(_pixelWidth, _pixelHeight);
        }

        private void DetachD3DImageBackBuffer()
        {
            if (_d3dImage == null) return;
            try
            {
                _d3dImage.Lock();
                try
                {
                    _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, IntPtr.Zero);
                }
                finally
                {
                    _d3dImage.Unlock();
                }
            }
            catch { }
        }

        internal void ReleaseIdleSurfaces()
        {
            if (_disposed) return;
            ReleaseSceneCache();
            ReleaseSizeDependentResources();
        }

        private void EnsureWriteableBitmapAndStaging(int pixelWidth, int pixelHeight)
        {
            if (_stagingTexture == null || _stagingTexture.Description.Width != pixelWidth || _stagingTexture.Description.Height != pixelHeight)
            {
                _stagingTexture?.Dispose();
                _stagingTexture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Read
                });
            }

            if (_writeableBitmap == null || _writeableBitmap.PixelWidth != pixelWidth || _writeableBitmap.PixelHeight != pixelHeight)
            {
                _writeableBitmap = new WriteableBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32, null);
                _presentNeedsFullBlit = true;
            }
        }

        public void RenderFull(IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items, float dpiX, float dpiY)
        {
            RenderFull(items, new Vector4(dpiX, dpiY, 0f, 0f), Vector4.Zero);
        }

        public void RenderFull(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            long sceneVersion = -1,
            bool isPreview = false)
        {
            if (!CanRender)
            {
                if (isPreview)
                {
                    GpuInkZoomDiagnostics.WarningThrottled("engine-preview-unrenderable",
                        "engine-render-rejected",
                        $"kind=preview reason=can-render-false healthy={IsHealthy} " +
                        $"size={_pixelWidth}x{_pixelHeight} devicesLost={IsDeviceLost()} " +
                        $"items={items?.Count ?? -1} v1={GpuInkZoomDiagnostics.Vector4(viewTransform)} " +
                        $"v2={GpuInkZoomDiagnostics.Vector4(viewTransform2)}",
                        250);
                }
                return;
            }
            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            long diagBuildsBefore = _sceneCacheBuildCount;
            long diagRenderId = Interlocked.Increment(ref _zoomDiagRenderSequence);
            long diagPreviewId = isPreview
                ? Interlocked.Increment(ref _zoomDiagPreviewRenderSequence)
                : 0;

            void TraceRender(string outcome, bool? batchedOverride = null)
            {
                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                long buildsDelta = _sceneCacheBuildCount - diagBuildsBefore;
                bool sampledPreview = isPreview
                    && GpuInkZoomDiagnostics.ShouldTraceSample(diagPreviewId, 6, 8);
                bool slow = elapsed >= 12 || buildsDelta > 0;
                if (!sampledPreview && !slow) return;
                string details =
                    $"render={diagRenderId} previewRender={diagPreviewId} " +
                    $"kind={(isPreview ? "preview" : "exact")} outcome={outcome} " +
                    $"items={items.Count} batched={batchedOverride?.ToString() ?? "n/a"} " +
                    $"v1={GpuInkZoomDiagnostics.Vector4(viewTransform)} " +
                    $"v2={GpuInkZoomDiagnostics.Vector4(viewTransform2)} " +
                    $"builds={diagBuildsBefore}->{_sceneCacheBuildCount} buildsDelta={buildsDelta} " +
                    $"sceneSourceSegments={_sceneSourceSegments} size={_pixelWidth}x{_pixelHeight} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} " +
                    $"targets={_l2WorkTexture?.Description.Width ?? 0}x{_l2WorkTexture?.Description.Height ?? 0} " +
                    $"presenting={(_usingD3DImage ? "d3dimage" : "writeableBitmap")}";
                GpuInkZoomDiagnostics.Trace("engine-render", details);
                if (elapsed >= 40)
                    GpuInkZoomDiagnostics.Warning("engine-render-slow", details);
            }

            try
            {
                if (IsDeviceLost() && !HandleDeviceFailure())
                {
                    TraceRender("device-lost");
                    return;
                }
                if (!CanRender)
                {
                    _isHealthy = false;
                    TraceRender("unrenderable-after-recovery");
                    return;
                }

                bool batched = RenderFullCore(items, viewTransform, viewTransform2, sceneVersion, isPreview, !_batchingDisabled);
                bool alreadyVerified = batched ? _batchedPathVerified : _singleStrokePathVerified;
                if (items.Count == 0 || !ShouldVerifyRenderedInk(isPreview) || alreadyVerified)
                {
                    TraceRender(items.Count == 0 ? "empty" : "verified-cached", batched);
                    return;
                }
                if (VerifyRenderedInk(items, viewTransform, viewTransform2, out string detail, out bool sampled))
                {
                    if (sampled)
                    {
                        if (batched) _batchedPathVerified = true;
                        else _singleStrokePathVerified = true;
                    }
                    TraceRender(sampled ? "verified" : "verified-sampled-skip", batched);
                    return;
                }

                if (IsDeviceLost())
                {
                    LogHelper.WriteLogToFile($"[GpuInk] 渲染后 D3D11 设备已丢失（{detail}），尝试恢复后重绘", LogHelper.LogType.Warning);
                    if (HandleDeviceFailure() && TryRedrawWithoutBatching(items, viewTransform, viewTransform2, isPreview))
                    {
                        TraceRender("device-recovered", false);
                        return;
                    }
                }
                else if (batched)
                {
                    _batchingDisabled = true;
                    LogHelper.WriteLogToFile($"[GpuInk] 批量绘制路径没有输出墨迹（{detail}），改为逐笔绘制重绘", LogHelper.LogType.Warning);
                    if (TryRedrawWithoutBatching(items, viewTransform, viewTransform2, isPreview))
                    {
                        TraceRender("unbatched-retry", false);
                        return;
                    }
                }

                LogHelper.WriteLogToFile($"[GpuInk] GPU 墨迹渲染校验失败（{detail}），回退到 WPF InkPresenter", LogHelper.LogType.Warning);
                TraceRender("verify-failed", batched);
                _lastFailureReason = "渲染校验失败";
                _isHealthy = false;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] RenderFull 失败: {ex.Message}", LogHelper.LogType.Warning);
                GpuInkZoomDiagnostics.Warning("engine-render-exception",
                    $"render={diagRenderId} previewRender={diagPreviewId} " +
                    $"kind={(isPreview ? "preview" : "exact")} items={items.Count} " +
                    $"exception={ex.GetType().Name}:{ex.Message} " +
                    $"size={_pixelWidth}x{_pixelHeight}");
                _lastFailureReason = "设备异常";
                if (!HandleDeviceFailure() || !CanRender)
                {
                    _lastFailureReason = "设备恢复失败";
                    _isHealthy = false;
                    TraceRender("exception-recovery-failed");
                    return;
                }
                try
                {
                    if (!TryRedrawWithoutBatching(items, viewTransform, viewTransform2, isPreview))
                    {
                        _lastFailureReason = "渲染校验失败";
                        _isHealthy = false;
                        TraceRender("exception-redraw-failed", false);
                    }
                    else
                    {
                        TraceRender("exception-recovered", false);
                    }
                }
                catch (Exception retryEx)
                {
                    LogHelper.WriteLogToFile($"[GpuInk] 恢复后重绘失败: {retryEx.Message}", LogHelper.LogType.Warning);
                    _lastFailureReason = "设备恢复失败";
                    _isHealthy = false;
                    TraceRender("exception-redraw-exception", false);
                }
            }
        }

        /// <summary>
        /// 执行一次全量重绘并呈现。返回本次是否走过批量（Mode 5）绘制路径。
        /// </summary>
        private bool RenderFullCore(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            long sceneVersion,
            bool isPreview,
            bool allowBatching)
        {
            bool batchedUsed = false;
            _context.ClearRenderTargetView(_l2WorkRtv, new Color4(0f, 0f, 0f, 0f));
            BindBasePipelineState(_pixelWidth, _pixelHeight);

            var fullClip = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            bool d2dDirty = false;

            if (items.Count == 0)
            {
                ReleaseSceneCache();
            }
            else if (allowBatching && sceneVersion >= 0
                     && EnsureSceneCache(items, sceneVersion, includePreviewLods: isPreview))
            {
                    int lod = SelectPreviewLod(isPreview);
                    ID3D11ShaderResourceView activeSegSrv = _sceneSegSrvs[lod];
                    var runs = isPreview && lod > 0 && _previewRuns != null ? _previewRuns : _sceneRuns;

                    bool sceneBound = false;
                    for (int i = 0; i < runs.Count; i++)
                    {
                        SceneRun run = runs[i];
                        if (run.IsBatched)
                        {
                            int segOffset = run.LodOffsets[lod];
                            int segCount = run.LodCounts[lod];
                            if (segCount <= 0 || activeSegSrv == null) continue;

                            if (d2dDirty)
                            {
                                BindBasePipelineState(_pixelWidth, _pixelHeight);
                                d2dDirty = false;
                                sceneBound = false;
                            }
                            if (!sceneBound)
                            {
                                _context.VSSetShaderResource(0, _scenePointSrv);
                                _context.VSSetShaderResource(2, activeSegSrv);
                                sceneBound = true;
                            }
                            _context.PSSetShaderResource(1, null);
                            _context.OMSetRenderTargets(_l2WorkRtv);
                            _context.OMSetBlendState(_premultipliedOverBlendState);
                            _context.RSSetScissorRect(0, 0, _pixelWidth, _pixelHeight);
                            UpdateConstantBuffer(new GpuInkDrawConstants
                            {
                                ScreenWidth = _pixelWidth,
                                ScreenHeight = _pixelHeight,
                                Mode = 5,
                                BufferOffset = (uint)segOffset,
                                ViewTransform = viewTransform,
                                ViewTransform2 = viewTransform2
                            });
                            _context.Draw((uint)segCount * 6u, 0);
                            batchedUsed = true;
                        }
                        else
                        {
                            if (sceneBound)
                            {
                                _context.VSSetShaderResource(0, _pointSrv);
                                _context.VSSetShaderResource(2, null);
                                sceneBound = false;
                            }
                            var item = items[run.StrokeIndex];
                            DrawSingleStroke(item.Entry, item.Stroke, viewTransform, viewTransform2, fullClip,
                                _l2WorkRtv, _l2WorkTexture, _pixelWidth, _pixelHeight, ref d2dDirty);
                        }
                    }

                    if (sceneBound)
                    {
                        _context.VSSetShaderResource(0, _pointSrv);
                        _context.VSSetShaderResource(2, null);
                    }
                }
                else
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        DrawSingleStroke(item.Entry, item.Stroke, viewTransform, viewTransform2, fullClip,
                            _l2WorkRtv, _l2WorkTexture, _pixelWidth, _pixelHeight, ref d2dDirty);
                    }
                }

            PresentRegion(fullClip);
            _needsFullRedrawAfterRecovery = false;
            return batchedUsed;
        }

        private bool TryRedrawWithoutBatching(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            bool isPreview)
        {
            if (!CanRender)
            {
                _isHealthy = false;
                return false;
            }
            RenderFullCore(items, viewTransform, viewTransform2, -1, isPreview, allowBatching: false);
            if (!VerifyRenderedInk(items, viewTransform, viewTransform2, out _, out bool sampled))
                return false;
            if (sampled)
                _singleStrokePathVerified = true;
            return true;
        }

        private bool CanRender => IsHealthy && _l2WorkRtv != null && _coverageRtv != null && _l2WorkTexture != null;

        private bool IsDeviceLost()
        {
            if (_device == null) return true;
            try
            {
                return _device.DeviceRemovedReason.Failure;
            }
            catch
            {
                return true;
            }
        }

        private bool ShouldVerifyRenderedInk(bool isPreview)
        {
            if (!isPreview) return true;
            // 密集页面预览走自适应抽稀，采样点不一定落在实际绘制的线段上，跳过校验。
            return _sceneTotalSegmentsLod0 <= LodSegmentThreshold;
        }

        private int SelectPreviewLod(bool isPreview)
        {
            if (!isPreview || _previewRuns == null)
            {
                return 0;
            }
            int selected = 0;
            for (int lod = 1; lod < SceneLodCount; lod++)
            {
                if (_sceneSegCounts[lod] <= 0 || _sceneSegSrvs[lod] == null) break;
                selected = lod;
                if (_sceneSegCounts[lod] <= PreviewSegmentBudget) break;
            }
            return selected;
        }

        private void EnsureProbeTexture()
        {
            if (_probeTexture != null) return;
            _probeTexture = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)(ProbePatchCount * ProbePatchSize),
                Height = ProbePatchSize,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });
        }

        /// <summary>
        /// 呈现完成后回读前几笔笔画中心线上的小采样块，确认 GPU 真的画出了墨迹。
        /// 驱动或设备异常时 D3D11 调用往往不抛异常，只是静默不画，没有这一步就只能等用户看到空白才发现。
        /// 返回 false 表示确认没有墨迹；无法判定（没有可采样点、表面太小）时返回 true。
        /// </summary>
        private unsafe bool VerifyRenderedInk(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            out string detail,
            out bool sampled,
            RawRect? dirtyConstraint = null)
        {
            detail = null;
            sampled = false;
            if (items == null || items.Count == 0) return true;
            if (_usingD3DImage && _l2PresentTexture == null) return true;
            if (!_usingD3DImage && _writeableBitmap == null) return true;

            int patch = Math.Min(ProbePatchSize, Math.Min(_pixelWidth, _pixelHeight));
            if (patch < 8) return true;

            float det = viewTransform.X * viewTransform.Y - viewTransform2.X * viewTransform2.Y;
            float radiusScale = MathF.Sqrt(MathF.Abs(det));
            if (!(radiusScale > 0f)) return true;

            int[] px = new int[ProbePatchCount];
            int[] py = new int[ProbePatchCount];
            int count = 0;

            for (int i = 0; i < items.Count && count < ProbePatchCount; i++)
            {
                GpuStrokeCacheEntry entry = items[i].Entry;
                if (entry == null || entry.IsEmpty || entry.Kind == GpuStrokeKind.D2DFallback) continue;
                GpuInkPoint[] pts = entry.Points;
                if (pts == null || pts.Length < 2 || entry.Opacity < 0.1f) continue;
                Vector4 sampleView = viewTransform;
                Vector4 sampleView2 = viewTransform2;
                if (entry.Kind == GpuStrokeKind.RectNib && entry.HasLocalNibRotation)
                    ApplyLocalNibRotation(entry, viewTransform, viewTransform2, out sampleView, out sampleView2);

                for (int c = 0; c < 3; c++)
                {
                    int index = c == 0 ? pts.Length / 2 : (c == 1 ? 0 : pts.Length - 1);
                    GpuInkPoint p = pts[index];
                    if (p.R1 * radiusScale < 0.5f) continue;
                    float fx = p.X * sampleView.X + p.Y * sampleView2.X + sampleView.Z;
                    float fy = p.X * sampleView2.Y + p.Y * sampleView.Y + sampleView.W;
                    if (!(fx >= 0f && fy >= 0f && fx < _pixelWidth && fy < _pixelHeight)) continue;
                    int ix = (int)fx;
                    int iy = (int)fy;
                    if (dirtyConstraint.HasValue)
                    {
                        RawRect dc = dirtyConstraint.Value;
                        if (ix < dc.Left || ix >= dc.Right || iy < dc.Top || iy >= dc.Bottom) continue;
                    }
                    px[count] = ix;
                    py[count] = iy;
                    count++;
                    break;
                }
            }

            if (count == 0) return true;
            sampled = true;

            if (!_usingD3DImage)
                return VerifyWriteableBitmapInk(px, py, count, patch, items.Count, out detail);

            try
            {
                EnsureProbeTexture();
                int half = patch / 2;
                for (int i = 0; i < count; i++)
                {
                    int x0 = Math.Clamp(px[i] - half, 0, _pixelWidth - patch);
                    int y0 = Math.Clamp(py[i] - half, 0, _pixelHeight - patch);
                    var box = new Box(x0, y0, 0, x0 + patch, y0 + patch, 1);
                    _context.CopySubresourceRegion(_probeTexture, 0, (uint)(i * patch), 0, 0, _l2PresentTexture, 0, box);
                }

                var mapped = _context.Map(_probeTexture, 0, MapMode.Read);
                try
                {
                    int maxAlpha = 0;
                    byte* basePtr = (byte*)mapped.DataPointer;
                    int pitch = (int)mapped.RowPitch;
                    for (int i = 0; i < count && maxAlpha < ProbeAlphaThreshold; i++)
                    {
                        for (int y = 0; y < patch; y++)
                        {
                            byte* row = basePtr + (long)y * pitch + (long)(i * patch) * 4;
                            for (int x = 0; x < patch; x++)
                            {
                                int a = row[x * 4 + 3];
                                if (a > maxAlpha) maxAlpha = a;
                            }
                        }
                    }

                    if (maxAlpha >= ProbeAlphaThreshold) return true;
                    detail = $"采样点全部透明 (maxAlpha={maxAlpha}, 采样数={count}, 笔画数={items.Count}, 呈现路径=D3DImage, 批量={!_batchingDisabled})";
                    return false;
                }
                finally
                {
                    _context.Unmap(_probeTexture, 0);
                }
            }
            catch (Exception ex)
            {
                detail = $"采样回读异常: {ex.Message}";
                return false;
            }
        }

        private unsafe bool VerifyWriteableBitmapInk(int[] px, int[] py, int count, int patch, int itemCount, out string detail)
        {
            detail = null;
            if (_writeableBitmap == null) return true;
            try
            {
                int wbW = _writeableBitmap.PixelWidth;
                int wbH = _writeableBitmap.PixelHeight;
                int effectivePatch = Math.Min(patch, Math.Min(wbW, wbH));
                if (effectivePatch < 1) return true;
                int half = effectivePatch / 2;
                int maxAlpha = 0;

                _writeableBitmap.Lock();
                try
                {
                    byte* basePtr = (byte*)_writeableBitmap.BackBuffer;
                    int stride = _writeableBitmap.BackBufferStride;
                    for (int i = 0; i < count && maxAlpha < ProbeAlphaThreshold; i++)
                    {
                        int x0 = Math.Clamp(px[i] - half, 0, wbW - effectivePatch);
                        int y0 = Math.Clamp(py[i] - half, 0, wbH - effectivePatch);
                        for (int y = 0; y < effectivePatch; y++)
                        {
                            byte* row = basePtr + (long)(y0 + y) * stride + (long)x0 * 4;
                            for (int x = 0; x < effectivePatch; x++)
                            {
                                int a = row[x * 4 + 3];
                                if (a > maxAlpha) maxAlpha = a;
                            }
                        }
                    }
                }
                finally
                {
                    _writeableBitmap.Unlock();
                }

                if (maxAlpha >= ProbeAlphaThreshold) return true;
                detail = $"采样点全部透明 (maxAlpha={maxAlpha}, 采样数={count}, 笔画数={itemCount}, 呈现路径=WriteableBitmap, 批量={!_batchingDisabled})";
                return false;
            }
            catch (Exception ex)
            {
                detail = $"位图校验异常: {ex.Message}";
                return false;
            }
        }

        private bool EnsureSceneCache(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            long sceneVersion,
            bool includePreviewLods)
        {
            if (_cachedSceneVersion == sceneVersion && _sceneRuns != null)
            {
                bool previewLodsReady = !includePreviewLods
                    || _previewRuns != null
                    || _sceneSourceSegments <= LodSegmentThreshold;
                if (previewLodsReady) return true;
            }

            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            ReleaseSceneCache();
            long diagBuild = ++_sceneCacheBuildCount;

            int totalPreviewPoints = 0;
            int totalPreviewSegments = 0;
            int totalExactSegments = 0;
            int maxPoints = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i].Entry;
                if (entry?.Points != null && entry.Points.Length > maxPoints)
                    maxPoints = entry.Points.Length;
                if (IsBatchableOpaqueCapsule(entry))
                    totalExactSegments += entry.Points.Length - 1;
                if (IsPreviewBatchable(entry))
                {
                    totalPreviewPoints += entry.Points.Length;
                    totalPreviewSegments += entry.Points.Length - 1;
                }
            }

            void TraceSceneBuild(string outcome, bool lodBuilt = false)
            {
                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                string details =
                    $"build={diagBuild} outcome={outcome} sceneVersion={sceneVersion} " +
                    $"items={items.Count} previewPoints={totalPreviewPoints} " +
                    $"previewSegments={totalPreviewSegments} exactSegments={totalExactSegments} " +
                    $"maxPoints={maxPoints} previewLodsRequested={includePreviewLods} lodBuilt={lodBuilt} " +
                    $"sceneSegments0={_sceneTotalSegmentsLod0} sourceSegments={_sceneSourceSegments} " +
                    $"runs={_sceneRuns?.Count ?? -1} previewRuns={_previewRuns?.Count ?? -1} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)}";
                GpuInkZoomDiagnostics.Trace("engine-scene-build", details);
                if (elapsed >= 30)
                    GpuInkZoomDiagnostics.Warning("engine-scene-build-slow", details);
            }

            if (totalPreviewSegments == 0)
            {
                _sceneRuns = new List<SceneRun>(items.Count);
                for (int i = 0; i < items.Count; i++)
                    _sceneRuns.Add(new SceneRun(SceneLodCount) { IsBatched = false, StrokeIndex = i });
                _sceneTotalSegmentsLod0 = 0;
                _cachedSceneVersion = sceneVersion;
                TraceSceneBuild("no-batchable-segments");
                return true;
            }

            bool buildLod = includePreviewLods && totalPreviewSegments > LodSegmentThreshold;
            var allPoints = new List<GpuInkPoint>(totalPreviewPoints);
            var segs = new List<GpuSceneSegment>[SceneLodCount];
            segs[0] = new List<GpuSceneSegment>(totalExactSegments);
            for (int lod = 1; lod < SceneLodCount; lod++)
                segs[lod] = buildLod
                    ? new List<GpuSceneSegment>(totalExactSegments / (1 << lod) + items.Count)
                    : null;
            var itemPointBase = buildLod ? new int[items.Count] : null;
            if (itemPointBase != null) Array.Fill(itemPointBase, -1);

            var exactRuns = new List<SceneRun>();
            bool inExactRun = false;
            int exactRunStart = 0;

            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i].Entry;
                int pointBase = -1;
                if (IsPreviewBatchable(entry))
                {
                    pointBase = allPoints.Count;
                    var points = entry.Points;
                    for (int p = 0; p < points.Length; p++) allPoints.Add(points[p]);
                    if (itemPointBase != null) itemPointBase[i] = pointBase;
                }

                if (!IsBatchableOpaqueCapsule(entry))
                {
                    if (inExactRun)
                    {
                        var completed = new SceneRun(SceneLodCount) { IsBatched = true };
                        completed.LodOffsets[0] = exactRunStart;
                        completed.LodCounts[0] = segs[0].Count - exactRunStart;
                        exactRuns.Add(completed);
                        inExactRun = false;
                    }
                    exactRuns.Add(new SceneRun(SceneLodCount) { IsBatched = false, StrokeIndex = i });
                    continue;
                }

                if (!inExactRun)
                {
                    exactRunStart = segs[0].Count;
                    inExactRun = true;
                }
                uint packedColor = PackColorRgba(entry.Color, entry.Opacity);
                int count = entry.Points.Length;
                for (int p = 0; p < count - 1; p++)
                    segs[0].Add(new GpuSceneSegment((uint)pointBase + (uint)p,
                        (uint)pointBase + (uint)(p + 1), packedColor));
            }
            if (inExactRun)
            {
                var completed = new SceneRun(SceneLodCount) { IsBatched = true };
                completed.LodOffsets[0] = exactRunStart;
                completed.LodCounts[0] = segs[0].Count - exactRunStart;
                exactRuns.Add(completed);
            }

            List<SceneRun> previewRuns = null;
            if (buildLod)
            {
                bool[] keep = new bool[maxPoints];
                var splitStack = new Stack<(int Start, int End)>();
                previewRuns = new List<SceneRun>(items.Count);
                var runStart = new int[SceneLodCount];
                bool inPreviewRun = false;

                void AddPreviewRun(bool batched, int strokeIndex)
                {
                    var run = new SceneRun(SceneLodCount) { IsBatched = batched, StrokeIndex = strokeIndex };
                    if (batched)
                    {
                        for (int lod = 1; lod < SceneLodCount; lod++)
                        {
                            run.LodOffsets[lod] = runStart[lod];
                            run.LodCounts[lod] = segs[lod].Count - runStart[lod];
                        }
                    }
                    previewRuns.Add(run);
                }

                for (int i = 0; i < items.Count; i++)
                {
                    var entry = items[i].Entry;
                    // Direct scene-segment batching uses source-over blending. Only opaque
                    // capsules can overlap safely that way; translucent ink and rectangular
                    // highlighters must keep the per-stroke MAX-coverage resolve pass or every
                    // segment inside the same stroke accumulates alpha again.
                    if (!IsPreviewBatchable(entry) || !IsBatchableOpaqueCapsule(entry))
                    {
                        if (inPreviewRun) { AddPreviewRun(true, -1); inPreviewRun = false; }
                        AddPreviewRun(false, i);
                        continue;
                    }
                    if (!inPreviewRun)
                    {
                        for (int lod = 1; lod < SceneLodCount; lod++)
                            runStart[lod] = segs[lod].Count;
                        inPreviewRun = true;
                    }
                    uint basePt = (uint)itemPointBase[i];
                    uint packedColor = PackColorRgba(entry.Color, entry.Opacity);
                    uint pad = PreviewSegmentPad(entry);
                    for (int lod = 1; lod < SceneLodCount; lod++)
                        AppendSimplifiedSegments(segs[lod], basePt, entry.Points, PreviewLodTolerances[lod - 1],
                            packedColor, pad, keep, splitStack);
                }
                if (inPreviewRun) AddPreviewRun(true, -1);
            }

            (_scenePointBuffer, _scenePointSrv) = CreateImmutableShaderBuffer(
                CollectionsMarshal.AsSpan(allPoints), Format.R32G32B32A32_Float);
            if (segs[0].Count > 0)
            {
                (_sceneSegBuffers[0], _sceneSegSrvs[0]) = CreateImmutableShaderBuffer(
                    CollectionsMarshal.AsSpan(segs[0]), Format.R32G32B32A32_UInt);
                _sceneSegCounts[0] = segs[0].Count;
            }
            if (buildLod)
            {
                for (int lod = 1; lod < SceneLodCount; lod++)
                {
                    if (segs[lod].Count == 0) continue;
                    (_sceneSegBuffers[lod], _sceneSegSrvs[lod]) =
                        CreateImmutableShaderBuffer(CollectionsMarshal.AsSpan(segs[lod]), Format.R32G32B32A32_UInt);
                    _sceneSegCounts[lod] = segs[lod].Count;
                }
            }

            _sceneRuns = exactRuns;
            _previewRuns = previewRuns;
            _sceneTotalSegmentsLod0 = totalExactSegments;
            _sceneSourceSegments = totalPreviewSegments;
            _cachedSceneVersion = sceneVersion;
            TraceSceneBuild("ready", buildLod);
            return true;
        }

        private static bool IsBatchableOpaqueCapsule(GpuStrokeCacheEntry entry)
            => entry != null && !entry.IsEmpty && entry.Kind == GpuStrokeKind.RoundCapsule && entry.Opacity >= 0.999f;

        private static bool IsPreviewBatchable(GpuStrokeCacheEntry entry)
            => entry != null && !entry.IsEmpty && entry.Kind != GpuStrokeKind.D2DFallback
                && entry.Points != null && entry.Points.Length >= 2;

        private static uint PreviewSegmentPad(GpuStrokeCacheEntry entry)
        {
            if (entry.Kind != GpuStrokeKind.RectNib) return 0;
            double angle = entry.HasLocalNibRotation
                ? Math.Atan2(entry.LocalNibSin, entry.LocalNibCos)
                : 0;
            short quantized = (short)Math.Round(angle / Math.PI * short.MaxValue);
            return 0x80000000u | (ushort)quantized;
        }

        private static uint PackColorRgba(System.Windows.Media.Color color, float opacity)
        {
            uint a = (uint)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
            return color.R | ((uint)color.G << 8) | ((uint)color.B << 16) | (a << 24);
        }

        private static void AppendSimplifiedSegments(
            List<GpuSceneSegment> dst,
            uint basePt,
            GpuInkPoint[] points,
            float tolerance,
            uint packedColor,
            uint pad,
            bool[] keep,
            Stack<(int Start, int End)> stack)
        {
            int count = points.Length;
            if (count < 2) return;
            MarkSimplifiedMask(points, count, tolerance, keep, stack);

            int previous = 0;
            for (int i = 1; i < count; i++)
            {
                if (!keep[i]) continue;
                dst.Add(new GpuSceneSegment(basePt + (uint)previous, basePt + (uint)i, packedColor, pad));
                previous = i;
            }
        }

        private static void MarkSimplifiedMask(
            GpuInkPoint[] points,
            int count,
            float tolerance,
            bool[] keep,
            Stack<(int Start, int End)> stack)
        {
            Array.Clear(keep, 0, count);
            keep[0] = true;
            keep[count - 1] = true;
            stack.Clear();
            stack.Push((0, count - 1));
            while (stack.Count > 0)
            {
                var (start, end) = stack.Pop();
                if (end - start <= 1) continue;
                GpuInkPoint a = points[start], b = points[end];
                double dx = b.X - a.X, dy = b.Y - a.Y;
                double lenSq = dx * dx + dy * dy;
                double maxError = 0;
                int split = -1;
                for (int i = start + 1; i < end; i++)
                {
                    GpuInkPoint p = points[i];
                    double t = lenSq > 1e-12
                        ? Math.Clamp(((p.X - a.X) * dx + (p.Y - a.Y) * dy) / lenSq, 0, 1)
                        : 0;
                    double px = a.X + dx * t, py = a.Y + dy * t;
                    double dist = Math.Sqrt((p.X - px) * (p.X - px) + (p.Y - py) * (p.Y - py));
                    double r1 = a.R1 + (b.R1 - a.R1) * t;
                    double r2 = a.R2 + (b.R2 - a.R2) * t;
                    double error = Math.Max(dist, Math.Max(Math.Abs(p.R1 - r1), Math.Abs(p.R2 - r2)));
                    if (error > maxError)
                    {
                        maxError = error;
                        split = i;
                    }
                }
                if (split < 0 || maxError <= tolerance) continue;
                keep[split] = true;
                stack.Push((start, split));
                stack.Push((split, end));
            }
        }

        private unsafe (ID3D11Buffer Buffer, ID3D11ShaderResourceView Srv) CreateImmutableShaderBuffer<T>(Span<T> data, Format typedFormat) where T : unmanaged
        {
            int count = data.Length;
            int stride = sizeof(T);
            var desc = new BufferDescription
            {
                ByteWidth = (uint)(count * stride),
                Usage = ResourceUsage.Immutable,
                BindFlags = BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = _useTypedBuffers ? ResourceOptionFlags.None : ResourceOptionFlags.BufferStructured,
                StructureByteStride = _useTypedBuffers ? 0u : (uint)stride
            };
            ID3D11Buffer buffer;
            fixed (T* p = data)
            {
                buffer = _device.CreateBuffer(desc, new SubresourceData(p));
            }
            var srv = _device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
            {
                Format = _useTypedBuffers ? typedFormat : Format.Unknown,
                ViewDimension = ShaderResourceViewDimension.Buffer,
                Buffer = new BufferShaderResourceView
                {
                    FirstElement = 0,
                    NumElements = (uint)count
                }
            });
            return (buffer, srv);
        }

        private void ReleaseSceneCache()
        {
            try
            {
                // Keep the per-stroke point SRV bound; only scene buffers are being replaced.
                // Clearing slot 0 here breaks the next DrawSingleStroke before it can rebind.
                _context?.VSSetShaderResource(0, _pointSrv);
                _context?.VSSetShaderResource(2, null);
            }
            catch { }
            for (int lod = 0; lod < SceneLodCount; lod++)
            {
                _sceneSegSrvs[lod]?.Dispose();
                _sceneSegSrvs[lod] = null;
                _sceneSegBuffers[lod]?.Dispose();
                _sceneSegBuffers[lod] = null;
                _sceneSegCounts[lod] = 0;
            }
            _scenePointSrv?.Dispose();
            _scenePointSrv = null;
            _scenePointBuffer?.Dispose();
            _scenePointBuffer = null;
            _sceneRuns = null;
            _previewRuns = null;
            _sceneTotalSegmentsLod0 = 0;
            _sceneSourceSegments = 0;
            _cachedSceneVersion = -1;
        }

        internal void InvalidateSceneCache() => ReleaseSceneCache();

        public void RenderIncrementalAppend(IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> newItems, float dpiX, float dpiY)
        {
            if (!CanRender || newItems.Count == 0) return;
            try
            {
                if (IsDeviceLost())
                {
                    HandleDeviceFailure();
                    return;
                }
                if (!CanRender)
                {
                    _isHealthy = false;
                    return;
                }

                var viewTransform = new Vector4(dpiX, dpiY, 0f, 0f);
                RawRect? dirty = RenderAppendCore(newItems, viewTransform);
                if (_singleStrokePathVerified) return;
                if (VerifyRenderedInk(newItems, viewTransform, Vector4.Zero, out string detail, out bool sampled, dirty))
                {
                    if (sampled)
                        _singleStrokePathVerified = true;
                    return;
                }

                LogHelper.WriteLogToFile($"[GpuInk] 增量绘制的墨迹校验失败（{detail}），回退到 WPF InkPresenter", LogHelper.LogType.Warning);
                _lastFailureReason = "渲染校验失败";
                _isHealthy = false;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] RenderIncrementalAppend 失败: {ex.Message}", LogHelper.LogType.Warning);
                _lastFailureReason = "设备异常";
                if (!HandleDeviceFailure() || !CanRender)
                {
                    _lastFailureReason = "设备恢复失败";
                    _isHealthy = false;
                    return;
                }
            }
        }

        /// <summary>
        /// 逐笔增量绘制并呈现新增笔画的脏矩形。返回实际呈现的脏矩形（没有可呈现内容时为 null）。
        /// </summary>
        private RawRect? RenderAppendCore(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> newItems,
            Vector4 viewTransform)
        {
            BindBasePipelineState(_pixelWidth, _pixelHeight);
            var fullClip = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            bool d2dDirty = false;
            bool hasDirty = false;
            RawRect dirty = default;

            for (int i = 0; i < newItems.Count; i++)
            {
                var item = newItems[i];
                var bounds = DrawSingleStroke(item.Entry, item.Stroke, viewTransform, Vector4.Zero, fullClip,
                    _l2WorkRtv, _l2WorkTexture, _pixelWidth, _pixelHeight, ref d2dDirty);
                if (bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
                {
                    if (!hasDirty) { dirty = bounds; hasDirty = true; }
                    else dirty = UnionRect(dirty, bounds);
                }
            }

            if (!hasDirty) return null;
            PresentRegion(dirty);
            return dirty;
        }

        public void RenderDirtyRect(IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> allItems, RawRect dirtyPx, float dpiX, float dpiY)
        {
            if (!CanRender) return;
            dirtyPx = IntersectRect(dirtyPx, new RawRect(0, 0, _pixelWidth, _pixelHeight));
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top) return;

            try
            {
                if (IsDeviceLost())
                {
                    HandleDeviceFailure();
                    return;
                }
                if (!CanRender)
                {
                    _isHealthy = false;
                    return;
                }

                BindBasePipelineState(_pixelWidth, _pixelHeight);

                // Pass 0: Clear dirty rectangle on L2 with blending disabled (mode 4).
                _context.OMSetRenderTargets(_l2WorkRtv);
                _context.OMSetBlendState(_opaqueBlendState);
                _context.RSSetScissorRect(dirtyPx.Left, dirtyPx.Top, dirtyPx.Right - dirtyPx.Left, dirtyPx.Bottom - dirtyPx.Top);
                UpdateConstantBuffer(new GpuInkDrawConstants
                {
                    ScreenWidth = _pixelWidth,
                    ScreenHeight = _pixelHeight,
                    Mode = 4,
                    RectBounds = new Vector4(dirtyPx.Left, dirtyPx.Top, dirtyPx.Right, dirtyPx.Bottom)
                });
                _context.Draw(6, 0);

                var viewTransform = new Vector4(dpiX, dpiY, 0f, 0f);
                bool d2dDirty = false;
                for (int i = 0; i < allItems.Count; i++)
                {
                    var item = allItems[i];
                    DrawSingleStroke(item.Entry, item.Stroke, viewTransform, Vector4.Zero, dirtyPx,
                        _l2WorkRtv, _l2WorkTexture, _pixelWidth, _pixelHeight, ref d2dDirty);
                }

                PresentRegion(dirtyPx);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] RenderDirtyRect 失败: {ex.Message}", LogHelper.LogType.Warning);
                HandleDeviceFailure();
            }
        }

        public BitmapSource RenderToBitmap(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> allItems,
            int pixelWidth, int pixelHeight,
            float scaleX, float scaleY, float offsetX, float offsetY)
        {
            if (!IsHealthy || pixelWidth <= 0 || pixelHeight <= 0) return null;
            pixelWidth = Math.Clamp(pixelWidth, 1, MaxTextureDimension);
            pixelHeight = Math.Clamp(pixelHeight, 1, MaxTextureDimension);

            ID3D11Texture2D offscreenTex = null;
            ID3D11RenderTargetView offscreenRtv = null;
            ID3D11Texture2D offscreenCovTex = null;
            ID3D11RenderTargetView offscreenCovRtv = null;
            ID3D11ShaderResourceView offscreenCovSrv = null;
            ID3D11Texture2D offscreenStaging = null;

            // Temporarily swap coverage resources if offscreen target is larger than current coverage target.
            var savedCovTex = _coverageTexture;
            var savedCovRtv = _coverageRtv;
            var savedCovSrv = _coverageSrv;
            var savedD2d = _d2dL2Target;

            try
            {
                offscreenTex = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                offscreenRtv = _device.CreateRenderTargetView(offscreenTex);

                if (_coverageTexture == null || _coverageTexture.Description.Width < pixelWidth || _coverageTexture.Description.Height < pixelHeight)
                {
                    offscreenCovTex = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)pixelWidth,
                        Height = (uint)pixelHeight,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.R8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                    });
                    offscreenCovRtv = _device.CreateRenderTargetView(offscreenCovTex);
                    offscreenCovSrv = _device.CreateShaderResourceView(offscreenCovTex);
                    _coverageTexture = offscreenCovTex;
                    _coverageRtv = offscreenCovRtv;
                    _coverageSrv = offscreenCovSrv;
                }

                _d2dL2Target = null;
                _context.ClearRenderTargetView(offscreenRtv, new Color4(0f, 0f, 0f, 0f));
                BindBasePipelineState(pixelWidth, pixelHeight);

                var viewTransform = new Vector4(scaleX, scaleY, offsetX, offsetY);
                var fullClip = new RawRect(0, 0, pixelWidth, pixelHeight);
                bool d2dDirty = false;
                for (int i = 0; i < allItems.Count; i++)
                {
                    var item = allItems[i];
                    DrawSingleStroke(item.Entry, item.Stroke, viewTransform, Vector4.Zero, fullClip,
                        offscreenRtv, offscreenTex, pixelWidth, pixelHeight, ref d2dDirty);
                }

                offscreenStaging = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Read
                });
                _context.CopyResource(offscreenStaging, offscreenTex);

                var wb = new WriteableBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32, null);
                CopyStagingToWriteableBitmap(offscreenStaging, wb, fullClip);
                wb.Freeze();
                return wb;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] RenderToBitmap 失败: {ex.Message}", LogHelper.LogType.Warning);
                return null;
            }
            finally
            {
                try
                {
                    _context?.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context?.VSSetShaderResource(0, null);
                    _context?.VSSetShaderResource(2, null);
                    _context?.PSSetShaderResource(1, null);
                    _context?.Flush();
                }
                catch { }
                if (!ReferenceEquals(_d2dL2Target, savedD2d))
                    _d2dL2Target?.Dispose();
                _d2dL2Target = savedD2d;
                _coverageTexture = savedCovTex;
                _coverageRtv = savedCovRtv;
                _coverageSrv = savedCovSrv;
                offscreenStaging?.Dispose();
                offscreenCovSrv?.Dispose();
                offscreenCovRtv?.Dispose();
                offscreenCovTex?.Dispose();
                offscreenRtv?.Dispose();
                offscreenTex?.Dispose();
            }
        }

        /// <summary>
        /// Renders the whole scene bounds into one low-resolution bitmap for gesture-time
        /// compositing. Preview runs use the adaptive scene LOD and cached preview entries,
        /// so dense imported pages do not re-rasterize every raw segment on each touch frame.
        /// </summary>
        public BitmapSource RenderScenePreviewToBitmap(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            WpfRect worldBounds,
            int maxDimension,
            long sceneVersion,
            float preferredScale = 1f)
        {
            if (!IsHealthy || items == null || items.Count == 0 || worldBounds.IsEmpty
                || worldBounds.Width <= 0 || worldBounds.Height <= 0)
                return null;

            maxDimension = Math.Clamp(maxDimension, 64, MaxTextureDimension);
            if (!(preferredScale > 0f) || !float.IsFinite(preferredScale)) preferredScale = 1f;
            double scale = Math.Min(preferredScale,
                maxDimension / Math.Max(worldBounds.Width, worldBounds.Height));
            int pixelWidth = Math.Clamp((int)Math.Ceiling(worldBounds.Width * scale), 1, MaxTextureDimension);
            int pixelHeight = Math.Clamp((int)Math.Ceiling(worldBounds.Height * scale), 1, MaxTextureDimension);
            float scaleX = pixelWidth / (float)worldBounds.Width;
            float scaleY = pixelHeight / (float)worldBounds.Height;
            float offsetX = (float)(-worldBounds.Left * scaleX);
            float offsetY = (float)(-worldBounds.Top * scaleY);
            var viewTransform = new Vector4(scaleX, scaleY, offsetX, offsetY);
            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            long diagBuildsBefore = _sceneCacheBuildCount;
            bool sceneCacheUsed = false;
            GpuInkZoomDiagnostics.Trace("engine-world-preview-begin",
                $"items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(worldBounds)} " +
                $"maxDimension={maxDimension} preferredScale={preferredScale.ToString("F4", CultureInfo.InvariantCulture)} " +
                $"scale={scale.ToString("F5", CultureInfo.InvariantCulture)} " +
                $"pixels={pixelWidth}x{pixelHeight} sceneVersion={sceneVersion} " +
                $"viewTransform={GpuInkZoomDiagnostics.Vector4(viewTransform)} " +
                $"sceneBuilds={_sceneCacheBuildCount}");

            ID3D11Texture2D offscreenTex = null;
            ID3D11RenderTargetView offscreenRtv = null;
            ID3D11Texture2D offscreenCovTex = null;
            ID3D11RenderTargetView offscreenCovRtv = null;
            ID3D11ShaderResourceView offscreenCovSrv = null;
            ID3D11Texture2D offscreenStaging = null;
            var savedCovTex = _coverageTexture;
            var savedCovRtv = _coverageRtv;
            var savedCovSrv = _coverageSrv;
            var savedD2d = _d2dL2Target;

            try
            {
                offscreenTex = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                offscreenRtv = _device.CreateRenderTargetView(offscreenTex);

                if (_coverageTexture == null
                    || _coverageTexture.Description.Width < pixelWidth
                    || _coverageTexture.Description.Height < pixelHeight)
                {
                    offscreenCovTex = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = (uint)pixelWidth,
                        Height = (uint)pixelHeight,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.R8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                    });
                    offscreenCovRtv = _device.CreateRenderTargetView(offscreenCovTex);
                    offscreenCovSrv = _device.CreateShaderResourceView(offscreenCovTex);
                    _coverageTexture = offscreenCovTex;
                    _coverageRtv = offscreenCovRtv;
                    _coverageSrv = offscreenCovSrv;
                }

                _d2dL2Target = null;
                _context.ClearRenderTargetView(offscreenRtv, new Color4(0f, 0f, 0f, 0f));
                BindBasePipelineState(pixelWidth, pixelHeight);

                var fullClip = new RawRect(0, 0, pixelWidth, pixelHeight);
                bool d2dDirty = false;
                if (EnsureSceneCache(items, sceneVersion, includePreviewLods: false))
                {
                    sceneCacheUsed = true;
                    // This bitmap is later compared against the exact settled surface. Simplified
                    // gesture LOD here becomes a visible position jump when the user zooms far in.
                    const int lod = 0;
                    var previewRuns = _sceneRuns;
                    bool sceneBound = false;
                    for (int i = 0; i < previewRuns.Count; i++)
                    {
                        SceneRun run = previewRuns[i];
                        if (run.IsBatched)
                        {
                            int segOffset = run.LodOffsets[lod];
                            int segCount = run.LodCounts[lod];
                            if (segCount <= 0 || _sceneSegSrvs[lod] == null) continue;
                            if (d2dDirty)
                            {
                                BindBasePipelineState(pixelWidth, pixelHeight);
                                d2dDirty = false;
                                sceneBound = false;
                            }
                            if (!sceneBound)
                            {
                                _context.VSSetShaderResource(0, _scenePointSrv);
                                _context.VSSetShaderResource(2, _sceneSegSrvs[lod]);
                                sceneBound = true;
                            }
                            _context.PSSetShaderResource(1, null);
                            _context.OMSetRenderTargets(offscreenRtv);
                            _context.OMSetBlendState(_premultipliedOverBlendState);
                            _context.RSSetScissorRect(0, 0, pixelWidth, pixelHeight);
                            UpdateConstantBuffer(new GpuInkDrawConstants
                            {
                                ScreenWidth = pixelWidth,
                                ScreenHeight = pixelHeight,
                                Mode = 5,
                                BufferOffset = (uint)segOffset,
                                ViewTransform = viewTransform,
                                ViewTransform2 = Vector4.Zero
                            });
                            _context.Draw((uint)segCount * 6u, 0);
                        }
                        else
                        {
                            if (sceneBound)
                            {
                                _context.VSSetShaderResource(0, _pointSrv);
                                _context.VSSetShaderResource(2, null);
                                sceneBound = false;
                            }
                            var item = items[run.StrokeIndex];
                            DrawSingleStroke(item.Entry, item.Stroke, viewTransform, Vector4.Zero, fullClip,
                                offscreenRtv, offscreenTex, pixelWidth, pixelHeight, ref d2dDirty);
                        }
                    }
                    if (sceneBound)
                    {
                        _context.VSSetShaderResource(0, _pointSrv);
                        _context.VSSetShaderResource(2, null);
                    }
                }
                else
                {
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        DrawSingleStroke(item.Entry, item.Stroke, viewTransform, Vector4.Zero, fullClip,
                            offscreenRtv, offscreenTex, pixelWidth, pixelHeight, ref d2dDirty);
                    }
                }

                offscreenStaging = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Read
                });
                _context.CopyResource(offscreenStaging, offscreenTex);
                var wb = new WriteableBitmap(pixelWidth, pixelHeight, 96, 96, PixelFormats.Pbgra32, null);
                CopyStagingToWriteableBitmap(offscreenStaging, wb, fullClip);
                wb.Freeze();
                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                long buildsDelta = _sceneCacheBuildCount - diagBuildsBefore;
                string details =
                    $"outcome=ready items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(worldBounds)} " +
                    $"bitmap={GpuInkZoomDiagnostics.Bitmap(wb)} pixels={pixelWidth}x{pixelHeight} " +
                    $"sceneCacheUsed={sceneCacheUsed} builds={diagBuildsBefore}->{_sceneCacheBuildCount} " +
                    $"buildsDelta={buildsDelta} sceneVersion={sceneVersion} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)}";
                GpuInkZoomDiagnostics.Trace("engine-world-preview", details);
                if (elapsed >= 40)
                    GpuInkZoomDiagnostics.Warning("engine-world-preview-slow", details);
                return wb;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] 预览场景渲染失败: {ex.Message}", LogHelper.LogType.Warning);
                GpuInkZoomDiagnostics.Warning("engine-world-preview-failed",
                    $"items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(worldBounds)} " +
                    $"pixels={pixelWidth}x{pixelHeight} sceneVersion={sceneVersion} " +
                    $"buildsDelta={_sceneCacheBuildCount - diagBuildsBefore} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted))} " +
                    $"exception={ex.GetType().Name}:{ex.Message}");
                return null;
            }
            finally
            {
                try
                {
                    _context?.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context?.VSSetShaderResource(0, null);
                    _context?.VSSetShaderResource(2, null);
                    _context?.PSSetShaderResource(1, null);
                    _context?.Flush();
                }
                catch { }
                if (!ReferenceEquals(_d2dL2Target, savedD2d))
                    _d2dL2Target?.Dispose();
                _d2dL2Target = savedD2d;
                _coverageTexture = savedCovTex;
                _coverageRtv = savedCovRtv;
                _coverageSrv = savedCovSrv;
                offscreenStaging?.Dispose();
                offscreenCovSrv?.Dispose();
                offscreenCovRtv?.Dispose();
                offscreenCovTex?.Dispose();
                offscreenRtv?.Dispose();
                offscreenTex?.Dispose();
            }
        }

        internal byte[] ReadBackL2Pixels()
        {
            if (!IsHealthy || _l2WorkTexture == null || _pixelWidth <= 0 || _pixelHeight <= 0) return null;
            using var tempStaging = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_pixelWidth,
                Height = (uint)_pixelHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });
            _context.CopyResource(tempStaging, _l2WorkTexture);
            var mapped = _context.Map(tempStaging, 0, MapMode.Read);
            try
            {
                int rowBytes = _pixelWidth * 4;
                byte[] pixels = new byte[rowBytes * _pixelHeight];
                unsafe
                {
                    byte* src = (byte*)mapped.DataPointer;
                    for (int y = 0; y < _pixelHeight; y++)
                    {
                        Marshal.Copy((IntPtr)(src + y * (int)mapped.RowPitch), pixels, y * rowBytes, rowBytes);
                    }
                }
                return pixels;
            }
            finally
            {
                _context.Unmap(tempStaging, 0);
            }
        }

        internal BitmapSource CaptureL2Bitmap()
        {
            if (!IsHealthy || _l2WorkTexture == null || _pixelWidth <= 0 || _pixelHeight <= 0)
                return null;
            long started = GpuInkZoomDiagnostics.StartTiming();
            ID3D11Texture2D staging = null;
            try
            {
                staging = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)_pixelWidth,
                    Height = (uint)_pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Staging,
                    BindFlags = BindFlags.None,
                    CPUAccessFlags = CpuAccessFlags.Read
                });
                _context.CopyResource(staging, _l2WorkTexture);
                var bitmap = new WriteableBitmap(
                    _pixelWidth, _pixelHeight, 96, 96, PixelFormats.Pbgra32, null);
                CopyStagingToWriteableBitmap(
                    staging, bitmap, new RawRect(0, 0, _pixelWidth, _pixelHeight));
                bitmap.Freeze();
                GpuInkZoomDiagnostics.Trace("engine-capture",
                    $"source=staging-l2 result={GpuInkZoomDiagnostics.Bitmap(bitmap)} " +
                    $"target={_pixelWidth}x{_pixelHeight} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))}");
                return bitmap;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 抓取视口预览失败: {ex.Message}", LogHelper.LogType.Warning);
                GpuInkZoomDiagnostics.Warning("engine-capture-failed",
                    $"source=staging-l2 target={_pixelWidth}x{_pixelHeight} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))} " +
                    $"exception={ex.GetType().Name}:{ex.Message}");
                return null;
            }
            finally
            {
                staging?.Dispose();
            }
        }

        internal BitmapSource CaptureOutputBitmap()
        {
            long started = GpuInkZoomDiagnostics.StartTiming();
            string fallbackReason = null;
            if (_d3dImage is SnapshotD3DImage snapshot)
            {
                try
                {
                    var bitmap = snapshot.CaptureBackBufferSnapshot();
                    if (bitmap != null)
                    {
                        GpuInkZoomDiagnostics.Trace("engine-capture",
                            $"source=d3dimage result={GpuInkZoomDiagnostics.Bitmap(bitmap)} " +
                            $"target={_pixelWidth}x{_pixelHeight} " +
                            $"frontAvailable={_d3dImage.IsFrontBufferAvailable} " +
                            $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))}");
                        return bitmap;
                    }
                    fallbackReason = "snapshot-returned-null";
                }
                catch (Exception ex)
                {
                    fallbackReason = $"snapshot-exception:{ex.GetType().Name}";
                    LogHelper.WriteLogToFile(
                        $"[GpuInk] 复制 D3DImage 快照失败: {ex.Message}", LogHelper.LogType.Warning);
                }
            }
            else
            {
                fallbackReason = _d3dImage == null
                    ? "d3dimage-null"
                    : $"d3dimage-type:{_d3dImage.GetType().Name}";
            }

            var fallback = CaptureL2Bitmap();
            string details =
                $"source=staging-fallback reason={fallbackReason} " +
                $"result={GpuInkZoomDiagnostics.Bitmap(fallback)} target={_pixelWidth}x{_pixelHeight} " +
                $"d3dImage={_d3dImage != null} frontAvailable={_d3dImage?.IsFrontBufferAvailable} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(GpuInkZoomDiagnostics.ElapsedMilliseconds(started))}";
            if (_d3dImage != null)
                GpuInkZoomDiagnostics.WarningThrottled("capture-fallback-staging",
                    "engine-capture-fallback", details, 250);
            else
                GpuInkZoomDiagnostics.Trace("engine-capture", details);
            return fallback;
        }

        private void BindBasePipelineState(int targetWidth, int targetHeight)
        {
            _context.IASetInputLayout(null);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.VSSetShader(_vertexShader);
            _context.VSSetConstantBuffer(0, _constantBuffer);
            _context.VSSetShaderResource(0, _pointSrv);
            _context.PSSetShader(_pixelShader);
            _context.PSSetConstantBuffer(0, _constantBuffer);
            _context.RSSetState(_scissorRasterState);
            _context.RSSetViewport(0, 0, targetWidth, targetHeight);
            _context.OMSetDepthStencilState(_depthStencilState);
        }

        private RawRect DrawSingleStroke(
            GpuStrokeCacheEntry entry,
            Stroke stroke,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            RawRect clipPx,
            ID3D11RenderTargetView targetRtv,
            ID3D11Texture2D targetTex,
            int targetW,
            int targetH,
            ref bool d2dDirty)
        {
            if (entry == null || entry.IsEmpty) return default;

            WpfRect b = entry.DipBounds;
            double x0, y0, x1, y1;
            if (viewTransform2.X == 0f && viewTransform2.Y == 0f)
            {
                x0 = b.Left * viewTransform.X + viewTransform.Z;
                y0 = b.Top * viewTransform.Y + viewTransform.W;
                x1 = b.Right * viewTransform.X + viewTransform.Z;
                y1 = b.Bottom * viewTransform.Y + viewTransform.W;
                if (x1 < x0) (x0, x1) = (x1, x0);
                if (y1 < y0) (y0, y1) = (y1, y0);
            }
            else
            {
                double bl = b.Left, bt = b.Top, br = b.Right, bb = b.Bottom;
                double cx0 = bl * viewTransform.X + bt * viewTransform2.X + viewTransform.Z;
                double cy0 = bl * viewTransform2.Y + bt * viewTransform.Y + viewTransform.W;
                double cx1 = br * viewTransform.X + bt * viewTransform2.X + viewTransform.Z;
                double cy1 = br * viewTransform2.Y + bt * viewTransform.Y + viewTransform.W;
                double cx2 = bl * viewTransform.X + bb * viewTransform2.X + viewTransform.Z;
                double cy2 = bl * viewTransform2.Y + bb * viewTransform.Y + viewTransform.W;
                double cx3 = br * viewTransform.X + bb * viewTransform2.X + viewTransform.Z;
                double cy3 = br * viewTransform2.Y + bb * viewTransform.Y + viewTransform.W;
                x0 = Math.Min(Math.Min(cx0, cx1), Math.Min(cx2, cx3));
                y0 = Math.Min(Math.Min(cy0, cy1), Math.Min(cy2, cy3));
                x1 = Math.Max(Math.Max(cx0, cx1), Math.Max(cx2, cx3));
                y1 = Math.Max(Math.Max(cy0, cy1), Math.Max(cy2, cy3));
            }

            int left = (int)Math.Floor(x0) - 2;
            int top = (int)Math.Floor(y0) - 2;
            int right = (int)Math.Ceiling(x1) + 2;
            int bottom = (int)Math.Ceiling(y1) + 2;
            RawRect strokeClip = IntersectRect(new RawRect(left, top, right, bottom), clipPx);
            if (strokeClip.Right <= strokeClip.Left || strokeClip.Bottom <= strokeClip.Top)
                return default;

            if (entry.Kind == GpuStrokeKind.D2DFallback)
            {
                DrawD2DFallbackStroke(entry, stroke, viewTransform, viewTransform2, strokeClip, targetTex);
                d2dDirty = true;
                return strokeClip;
            }

            Vector4 drawViewTransform = viewTransform;
            Vector4 drawViewTransform2 = viewTransform2;
            if (entry.Kind == GpuStrokeKind.RectNib && entry.HasLocalNibRotation)
                ApplyLocalNibRotation(entry, viewTransform, viewTransform2, out drawViewTransform, out drawViewTransform2);

            if (d2dDirty)
            {
                BindBasePipelineState(targetW, targetH);
                d2dDirty = false;
            }

            int scW = strokeClip.Right - strokeClip.Left;
            int scH = strokeClip.Bottom - strokeClip.Top;
            var rectVec = new Vector4(strokeClip.Left, strokeClip.Top, strokeClip.Right, strokeClip.Bottom);

            _context.RSSetScissorRect(strokeClip.Left, strokeClip.Top, scW, scH);

            // Pass 1: Clear stroke's coverage region to 0.
            _context.PSSetShaderResource(1, null);
            _context.OMSetRenderTargets(_coverageRtv);
            _context.OMSetBlendState(_opaqueBlendState);
            UpdateConstantBuffer(new GpuInkDrawConstants
            {
                ScreenWidth = targetW,
                ScreenHeight = targetH,
                Mode = 2,
                RectBounds = rectVec
            });
            _context.Draw(6, 0);

            // Pass 2: Accumulate per-segment coverage with MAX blend.
            _context.OMSetBlendState(_coverageMaxBlendState);
            GpuInkPoint[] pts = entry.Points;
            uint drawMode = (uint)(entry.Kind == GpuStrokeKind.RectNib ? 1 : 0);
            int totalPoints = pts.Length;
            int startIndex = 0;

            while (startIndex < totalPoints - 1)
            {
                int remaining = totalPoints - startIndex;
                int batchCount = Math.Min(remaining, MaxPointCapacity);

                MapMode mapMode = MapMode.WriteNoOverwrite;
                if (!_supportsMapNoOverwriteOnDynamicBufferSrv || _bufferHead + batchCount > MaxPointCapacity)
                {
                    mapMode = MapMode.WriteDiscard;
                    _bufferHead = 0;
                }

                uint bufferOffset = (uint)_bufferHead;
                UploadPoints(pts, startIndex, batchCount, (int)bufferOffset, mapMode);
                _bufferHead += batchCount;

                UpdateConstantBuffer(new GpuInkDrawConstants
                {
                    ScreenWidth = targetW,
                    ScreenHeight = targetH,
                    Mode = drawMode,
                    BufferOffset = bufferOffset,
                    ViewTransform = drawViewTransform,
                    ViewTransform2 = drawViewTransform2,
                    RectBounds = rectVec
                });
                _context.Draw((uint)(batchCount - 1) * 6u, 0);

                // Overlap 1 point so adjacent chunks share a continuous segment.
                startIndex += batchCount - 1;
            }

            // Pass 3: Resolve coverage texture onto L2 using premultiplied source-over.
            _context.OMSetRenderTargets(targetRtv);
            _context.PSSetShaderResource(1, _coverageSrv);
            _context.OMSetBlendState(_premultipliedOverBlendState);
            UpdateConstantBuffer(new GpuInkDrawConstants
            {
                ScreenWidth = targetW,
                ScreenHeight = targetH,
                Mode = 3,
                Color = new Vector4(entry.Color.R / 255f, entry.Color.G / 255f, entry.Color.B / 255f, entry.Opacity),
                RectBounds = rectVec
            });
            _context.Draw(6, 0);
            _context.PSSetShaderResource(1, null);

            return strokeClip;
        }

        /// <summary>
        /// Rectangular nibs with a local rotation are cached in a frame rotated by -angle.
        /// Right-multiplying the draw transform by +angle keeps stroke centers in place
        /// while presenting the nib's local axes as the shader's rectangle axes.
        /// </summary>
        private static void ApplyLocalNibRotation(
            GpuStrokeCacheEntry entry,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            out Vector4 rotatedViewTransform,
            out Vector4 rotatedViewTransform2)
        {
            float cos = entry.LocalNibCos;
            float sin = entry.LocalNibSin;
            float a = viewTransform.X;
            float b = viewTransform2.X;
            float c = viewTransform2.Y;
            float d = viewTransform.Y;
            rotatedViewTransform = new Vector4(
                a * cos + b * sin,
                -c * sin + d * cos,
                viewTransform.Z,
                viewTransform.W);
            rotatedViewTransform2 = new Vector4(
                -a * sin + b * cos,
                c * cos + d * sin,
                viewTransform2.Z,
                viewTransform2.W);
        }

        private unsafe void UploadPoints(GpuInkPoint[] points, int startIndex, int count, int dstElementOffset, MapMode mapMode)
        {
            var mapped = _context.Map(_pointBuffer, 0, mapMode);
            try
            {
                int stride = sizeof(GpuInkPoint);
                fixed (GpuInkPoint* pSrc = &points[startIndex])
                {
                    byte* pDst = (byte*)mapped.DataPointer + dstElementOffset * stride;
                    long bytes = (long)count * stride;
                    Buffer.MemoryCopy(pSrc, pDst, bytes, bytes);
                }
            }
            finally
            {
                _context.Unmap(_pointBuffer, 0);
            }
        }

        private unsafe void UpdateConstantBuffer(in GpuInkDrawConstants constants)
        {
            var mapped = _context.Map(_constantBuffer, 0, MapMode.WriteDiscard);
            try
            {
                *(GpuInkDrawConstants*)mapped.DataPointer = constants;
            }
            finally
            {
                _context.Unmap(_constantBuffer, 0);
            }
        }

        private void DrawD2DFallbackStroke(
            GpuStrokeCacheEntry entry,
            Stroke stroke,
            Vector4 viewTransform,
            Vector4 viewTransform2,
            RawRect clipPx,
            ID3D11Texture2D targetTex)
        {
            if (stroke == null) return;
            Geometry wpfGeom = stroke is FilledGlyphStroke glyph
                ? glyph.GlyphGeometry
                : stroke.GetGeometry();
            if (wpfGeom == null || wpfGeom.IsEmpty()) return;

            PathGeometry flattened = wpfGeom.GetFlattenedPathGeometry(0.25, ToleranceType.Absolute);
            if (flattened == null || flattened.Figures.Count == 0) return;

            if (_d2dFactory == null)
                _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(Vortice.Direct2D1.FactoryType.SingleThreaded);

            if (_d2dL2Target == null)
            {
                using var dxgiSurface = targetTex.QueryInterface<IDXGISurface>();
                var rtProps = new RenderTargetProperties(
                    RenderTargetType.Default,
                    new D2DPixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
                    96f, 96f,
                    RenderTargetUsage.None,
                    Vortice.Direct2D1.FeatureLevel.Default);
                _d2dL2Target = _d2dFactory.CreateDxgiSurfaceRenderTarget(dxgiSurface, rtProps);
            }

            // Unbind RTVs before D2D renders to the DXGI surface.
            _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
            _context.PSSetShaderResource(1, null);

            using var d2dPath = _d2dFactory.CreatePathGeometry();
            using (var sink = d2dPath.Open())
            {
                sink.SetFillMode(flattened.FillRule == System.Windows.Media.FillRule.Nonzero
                    ? Vortice.Direct2D1.FillMode.Winding
                    : Vortice.Direct2D1.FillMode.Alternate);

                foreach (var fig in flattened.Figures)
                {
                    sink.BeginFigure(new Vector2((float)fig.StartPoint.X, (float)fig.StartPoint.Y), FigureBegin.Filled);
                    foreach (var seg in fig.Segments)
                    {
                        if (seg is LineSegment line)
                        {
                            sink.AddLine(new Vector2((float)line.Point.X, (float)line.Point.Y));
                        }
                        else if (seg is PolyLineSegment poly)
                        {
                            foreach (var pt in poly.Points)
                                sink.AddLine(new Vector2((float)pt.X, (float)pt.Y));
                        }
                    }
                    sink.EndFigure(fig.IsClosed ? FigureEnd.Closed : FigureEnd.Open);
                }
                sink.Close();
            }

            var brushColor = new Color4(
                entry.Color.R / 255f,
                entry.Color.G / 255f,
                entry.Color.B / 255f,
                entry.Opacity);
            using var brush = _d2dL2Target.CreateSolidColorBrush(brushColor);

            _d2dL2Target.BeginDraw();
            _d2dL2Target.Transform = Matrix3x2.Identity;
            _d2dL2Target.PushAxisAlignedClip(
                new RawRectF(clipPx.Left, clipPx.Top, clipPx.Right, clipPx.Bottom),
                AntialiasMode.Aliased);
            _d2dL2Target.Transform = new Matrix3x2(
                viewTransform.X, viewTransform2.Y,
                viewTransform2.X, viewTransform.Y,
                viewTransform.Z, viewTransform.W);
            _d2dL2Target.FillGeometry(d2dPath, brush);
            _d2dL2Target.PopAxisAlignedClip();
            _d2dL2Target.EndDraw();
        }

        private void PresentRegion(RawRect dirtyPx)
        {
            if (_usingD3DImage)
            {
                if (!IsD3DImagePathUsable(out bool permanentFailure))
                {
                    if (permanentFailure)
                    {
                        LogHelper.WriteLogToFile("[GpuInk] D3D9Ex 共享表面已不可用，永久改用 WriteableBitmap 呈现", LogHelper.LogType.Warning);
                        _d3d9BridgeFailed = true;
                    }
                    string details =
                        $"permanent={permanentFailure} d3dImage={_d3dImage != null} " +
                        $"frontAvailable={_d3dImage?.IsFrontBufferAvailable} " +
                        $"presentTexture={_l2PresentTexture != null} bridge={_d3d9Bridge != null} " +
                        $"bridgeFailed={_d3d9BridgeFailed} pixelSize={_pixelWidth}x{_pixelHeight}";
                    if (permanentFailure)
                        GpuInkZoomDiagnostics.Warning("engine-present-fallback", details);
                    else
                        GpuInkZoomDiagnostics.WarningThrottled("present-frontbuffer-fallback",
                            "engine-present-fallback", details, 250);
                    FallbackToWriteableBitmap();
                }
                else
                {
                    PresentViaD3DImage(dirtyPx);
                    return;
                }
            }

            PresentViaWriteableBitmap(dirtyPx);
        }

        private bool IsD3DImagePathUsable(out bool permanentFailure)
        {
            permanentFailure = false;
            if (_d3dImage == null || _l2PresentTexture == null || _d3d9Bridge == null || _d3d9BridgeFailed)
            {
                permanentFailure = true;
                return false;
            }
            if (!_d3d9Bridge.IsDeviceOperational())
            {
                permanentFailure = true;
                return false;
            }
            return _d3dImage.IsFrontBufferAvailable;
        }

        /// <summary>
        /// 新的呈现目标（新建的 WriteableBitmap / 重新创建的表面）必须先整帧拷贝一次，
        /// 否则只拷贝脏矩形会留下未初始化的透明区域。
        /// </summary>
        private RawRect ExpandDirtyRect(RawRect dirtyPx)
        {
            if (_presentNeedsFullBlit)
            {
                _presentNeedsFullBlit = false;
                dirtyPx = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            }
            return IntersectRect(dirtyPx, new RawRect(0, 0, _pixelWidth, _pixelHeight));
        }

        private void PresentViaD3DImage(RawRect dirtyPx)
        {
            dirtyPx = ExpandDirtyRect(dirtyPx);
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top) return;

            bool isFullRect = dirtyPx.Left == 0 && dirtyPx.Top == 0 &&
                dirtyPx.Right == _pixelWidth && dirtyPx.Bottom == _pixelHeight;
            _d3dImage.Lock();
            try
            {
                if (isFullRect)
                {
                    _context.CopyResource(_l2PresentTexture, _l2WorkTexture);
                }
                else
                {
                    var box = new Box(dirtyPx.Left, dirtyPx.Top, 0, dirtyPx.Right, dirtyPx.Bottom, 1);
                    _context.CopySubresourceRegion(_l2PresentTexture, 0, (uint)dirtyPx.Left, (uint)dirtyPx.Top, 0, _l2WorkTexture, 0, box);
                }
                WaitForGpuCompletionBounded();
                if (IsDeviceLost())
                    throw new InvalidOperationException("呈现到 D3DImage 共享纹理时 D3D11 设备已丢失");
                _d3dImage.AddDirtyRect(new Int32Rect(
                    dirtyPx.Left, dirtyPx.Top,
                    dirtyPx.Right - dirtyPx.Left,
                    dirtyPx.Bottom - dirtyPx.Top));
            }
            finally
            {
                _d3dImage.Unlock();
            }
        }

        private void PresentViaWriteableBitmap(RawRect dirtyPx)
        {
            dirtyPx = ExpandDirtyRect(dirtyPx);
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top) return;
            if (_writeableBitmap == null || _stagingTexture == null) return;

            var box = new Box(dirtyPx.Left, dirtyPx.Top, 0, dirtyPx.Right, dirtyPx.Bottom, 1);
            _context.CopySubresourceRegion(_stagingTexture, 0, (uint)dirtyPx.Left, (uint)dirtyPx.Top, 0, _l2WorkTexture, 0, box);
            if (IsDeviceLost())
                throw new InvalidOperationException("呈现到回读纹理时 D3D11 设备已丢失");
            CopyStagingToWriteableBitmap(_stagingTexture, _writeableBitmap, dirtyPx);
        }

        private void WaitForGpuCompletionBounded()
        {
            if (_eventQuery == null)
            {
                long flushStarted = GpuInkZoomDiagnostics.StartTiming();
                _context.Flush();
                double flushMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(flushStarted);
                if (flushMs >= 10)
                {
                    GpuInkZoomDiagnostics.TraceThrottled("present-flush-slow-no-query",
                        "engine-present-wait",
                        $"outcome=flush-no-query ms={GpuInkZoomDiagnostics.Milliseconds(flushMs)} " +
                        $"size={_pixelWidth}x{_pixelHeight}",
                        100);
                }
                return;
            }
            long started = GpuInkZoomDiagnostics.StartTiming();
            _context.End(_eventQuery);
            _context.Flush();

            long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            // 墨迹铺满 4K 屏幕时，精确帧的 GPU 栅格化可能明显超过 100ms。
            // 超时后立刻撤掉预览会把尚未写完的 D3DImage 表面亮出来，表现为闪动和残影；
            // 这里等到真正的 Event Query 完成，并仅用 1s 作为设备挂死保护。
            long maxWaitTicks = System.Diagnostics.Stopwatch.Frequency; // 1000ms
            bool completed = false;
            int spins = 0;
            while (true)
            {
                if (_context.GetData(_eventQuery, AsyncGetDataFlags.None, out int done) && done != 0)
                {
                    completed = true;
                    break;
                }
                if (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks >= maxWaitTicks)
                    break;
                if (spins < 256) Thread.SpinWait(64);
                else Thread.Sleep(1);
                spins++;
            }
            double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(started);
            if (elapsed >= 10 || !completed)
            {
                string details =
                    $"outcome={(completed ? "completed" : "timeout")} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)} spins={spins} " +
                    $"size={_pixelWidth}x{_pixelHeight} d3dImage={_usingD3DImage}";
                GpuInkZoomDiagnostics.TraceThrottled("present-wait-slow", "engine-present-wait", details, 100);
                if (!completed || elapsed >= 25)
                    GpuInkZoomDiagnostics.WarningThrottled("present-wait-warning",
                        "engine-present-wait-warning", details, 250);
            }
        }

        private unsafe void CopyStagingToWriteableBitmap(ID3D11Texture2D staging, WriteableBitmap wb, RawRect dirtyPx)
        {
            var mapped = _context.Map(staging, 0, MapMode.Read);
            try
            {
                wb.Lock();
                try
                {
                    int srcPitch = (int)mapped.RowPitch;
                    int dstPitch = wb.BackBufferStride;
                    byte* pSrcBase = (byte*)mapped.DataPointer;
                    byte* pDstBase = (byte*)wb.BackBuffer;
                    int copyBytes = (dirtyPx.Right - dirtyPx.Left) * 4;
                    int xOff = dirtyPx.Left * 4;

                    for (int y = dirtyPx.Top; y < dirtyPx.Bottom; y++)
                    {
                        Buffer.MemoryCopy(
                            pSrcBase + (long)y * srcPitch + xOff,
                            pDstBase + (long)y * dstPitch + xOff,
                            copyBytes,
                            copyBytes);
                    }
                    wb.AddDirtyRect(new Int32Rect(
                        dirtyPx.Left, dirtyPx.Top,
                        dirtyPx.Right - dirtyPx.Left,
                        dirtyPx.Bottom - dirtyPx.Top));
                }
                finally
                {
                    wb.Unlock();
                }
            }
            finally
            {
                _context.Unmap(staging, 0);
            }
        }

        private bool HandleDeviceFailure()
        {
            if (_disposed) return false;
            if (_deviceLostRecoveryAttempted)
            {
                _lastFailureReason = "设备恢复失败";
                _isHealthy = false;
                return false;
            }
            _deviceLostRecoveryAttempted = true;
            LogHelper.WriteLogToFile("[GpuInk] 尝试从 D3D11 设备异常中恢复...", LogHelper.LogType.Warning);
            int w = _pixelWidth, h = _pixelHeight;
            ReleaseAllResources();
            if (!Initialize(preserveD3D9Failure: true))
            {
                _lastFailureReason ??= "设备恢复失败";
                _isHealthy = false;
                return false;
            }
            if (w > 0 && h > 0 && !EnsureSurfaceSize(w, h))
            {
                _lastFailureReason = "设备恢复失败";
                _isHealthy = false;
                return false;
            }
            if (_isHealthy)
            {
                _lastFailureReason = null;
                _needsFullRedrawAfterRecovery = true;
            }
            return _isHealthy;
        }

        private static RawRect IntersectRect(RawRect a, RawRect b) => new(
            Math.Max(a.Left, b.Left),
            Math.Max(a.Top, b.Top),
            Math.Min(a.Right, b.Right),
            Math.Min(a.Bottom, b.Bottom));

        private static RawRect UnionRect(RawRect a, RawRect b) => new(
            Math.Min(a.Left, b.Left),
            Math.Min(a.Top, b.Top),
            Math.Max(a.Right, b.Right),
            Math.Max(a.Bottom, b.Bottom));

        private static byte[] LoadEmbeddedResource(string name)
        {
            using Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (stream == null) return null;
            using var ms = new MemoryStream((int)stream.Length);
            stream.CopyTo(ms);
            return ms.ToArray();
        }

        private void ReleaseSizeDependentResources()
        {
            try
            {
                if (_context != null)
                {
                    _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context.PSSetShaderResource(1, null);
                    _context.VSSetShaderResource(0, null);
                    _context.VSSetShaderResource(2, null);
                    WaitForGpuCompletionBounded();
                    _context.ClearState();
                    _context.Flush();
                }
            }
            catch { }
            DetachD3DImageBackBuffer();
            _usingD3DImage = false;
            _presentNeedsFullBlit = true;
            _d2dL2Target?.Dispose();
            _d2dL2Target = null;
            _d3d9Bridge?.ReleaseSharedSurface();
            _stagingTexture?.Dispose();
            _stagingTexture = null;
            _writeableBitmap = null;
            _coverageSrv?.Dispose();
            _coverageSrv = null;
            _coverageRtv?.Dispose();
            _coverageRtv = null;
            _coverageTexture?.Dispose();
            _coverageTexture = null;
            _l2PresentTexture?.Dispose();
            _l2PresentTexture = null;
            _l2WorkRtv?.Dispose();
            _l2WorkRtv = null;
            _l2WorkTexture?.Dispose();
            _l2WorkTexture = null;
            _pixelWidth = 0;
            _pixelHeight = 0;
            try
            {
                using var dxgiDevice = _device?.QueryInterface<IDXGIDevice3>();
                dxgiDevice?.Trim();
            }
            catch { }
        }

        private void ReleaseAllResources()
        {
            ReleaseSceneCache();
            ReleaseSizeDependentResources();
            _probeTexture?.Dispose();
            _probeTexture = null;
            _d2dFactory?.Dispose();
            _d2dFactory = null;
            _d3d9Bridge?.Dispose();
            _d3d9Bridge = null;
            _eventQuery?.Dispose();
            _eventQuery = null;
            _depthStencilState?.Dispose();
            _depthStencilState = null;
            _noScissorRasterState?.Dispose();
            _noScissorRasterState = null;
            _scissorRasterState?.Dispose();
            _scissorRasterState = null;
            _premultipliedOverBlendState?.Dispose();
            _premultipliedOverBlendState = null;
            _coverageMaxBlendState?.Dispose();
            _coverageMaxBlendState = null;
            _opaqueBlendState?.Dispose();
            _opaqueBlendState = null;
            _pointSrv?.Dispose();
            _pointSrv = null;
            _pointBuffer?.Dispose();
            _pointBuffer = null;
            _constantBuffer?.Dispose();
            _constantBuffer = null;
            _pixelShader?.Dispose();
            _pixelShader = null;
            _vertexShader?.Dispose();
            _vertexShader = null;
            _context?.Dispose();
            _context = null;
            _device?.Dispose();
            _device = null;
            _isHealthy = false;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            ReleaseAllResources();
        }
    }
}
