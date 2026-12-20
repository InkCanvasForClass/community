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
        private const string VsResourceName = "InkCanvas.GpuInk.VS.cso";
        private const string PsResourceName = "InkCanvas.GpuInk.PS.cso";

        private struct SceneRun
        {
            public bool IsBatched;
            public int StrokeIndex;
            public int Lod0Offset;
            public int Lod0Count;
            public int Lod1Offset;
            public int Lod1Count;
            public int Lod2Offset;
            public int Lod2Count;
        }

        private static readonly FeatureLevel[] SupportedFeatureLevels =
        {
            FeatureLevel.Level_11_1,
            FeatureLevel.Level_11_0
        };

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
        private bool _supportsMapNoOverwriteOnDynamicBufferSrv;
        private int _bufferHead;
        private bool _isHealthy;
        private bool _deviceLostRecoveryAttempted;
        private bool _disposed;

        // Persistent VRAM scene cache for zero-upload batched pan/zoom/rotate rendering.
        private long _cachedSceneVersion = -1;
        private ID3D11Buffer _scenePointBuffer;
        private ID3D11ShaderResourceView _scenePointSrv;
        private ID3D11Buffer _sceneSegBufferLod0;
        private ID3D11ShaderResourceView _sceneSegSrvLod0;
        private ID3D11Buffer _sceneSegBufferLod1;
        private ID3D11ShaderResourceView _sceneSegSrvLod1;
        private ID3D11Buffer _sceneSegBufferLod2;
        private ID3D11ShaderResourceView _sceneSegSrvLod2;
        private List<SceneRun> _sceneRuns;
        private int _sceneTotalSegmentsLod0;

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
        public bool UsingD3DImage => _usingD3DImage && _d3dImage != null;
        public int PixelWidth => _pixelWidth;
        public int PixelHeight => _pixelHeight;
        internal bool HasSceneCache => _sceneRuns != null;
        public ImageSource OutputImageSource => _usingD3DImage && _d3dImage != null
            ? (ImageSource)_d3dImage
            : _writeableBitmap;
        public D3DImage SharedD3DImage => _d3dImage;

        public static GpuInkD3D11Engine TryCreate()
        {
            var engine = new GpuInkD3D11Engine();
            try
            {
                if (!engine.Initialize())
                {
                    engine.Dispose();
                    return null;
                }
                return engine;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] D3D11 初始化异常: {ex.Message}", LogHelper.LogType.Warning);
                engine.Dispose();
                return null;
            }
        }

        private bool Initialize()
        {
            byte[] vsBytes = LoadEmbeddedResource(VsResourceName);
            byte[] psBytes = LoadEmbeddedResource(PsResourceName);
            if (vsBytes == null || psBytes == null)
            {
                LogHelper.WriteLogToFile("[GpuInk] 找不到内嵌着色器字节码资源", LogHelper.LogType.Warning);
                return false;
            }

            if (!TryCreateDevice(DriverType.Hardware, out _device, out _context))
            {
                LogHelper.WriteLogToFile("[GpuInk] 硬件 D3D11 创建失败，尝试 WARP 软件光栅化", LogHelper.LogType.Warning);
                if (!TryCreateDevice(DriverType.Warp, out _device, out _context))
                    return false;
                _isHardware = false;
            }
            else
            {
                _isHardware = true;
            }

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
                MiscFlags = ResourceOptionFlags.BufferStructured,
                StructureByteStride = (uint)pointStride
            });

            _pointSrv = _device.CreateShaderResourceView(_pointBuffer, new ShaderResourceViewDescription
            {
                Format = Format.Unknown,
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

            if (_isHardware)
            {
                _d3d9Bridge = D3D9ExSharedSurfaceBridge.TryCreate();
                if (_d3d9Bridge != null)
                {
                    _d3dImage ??= new D3DImage();
                    _usingD3DImage = true;
                }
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
                SupportedFeatureLevels,
                out device,
                out _,
                out context);
            return hr.Success && device != null && context != null;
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
                _pixelWidth = pixelWidth;
                _pixelHeight = pixelHeight;

                bool tryShared = _isHardware && _d3d9Bridge != null && _d3d9Bridge.IsAvailable && _d3dImage != null;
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
            if (!_isHardware || _d3d9Bridge == null || !_d3d9Bridge.IsAvailable || _d3dImage == null || _l2PresentTexture == null)
                return false;
            try
            {
                IntPtr surfacePtr = _d3d9Bridge.SurfacePointer;
                if (surfacePtr == IntPtr.Zero)
                {
                    using var dxgiResource = _l2PresentTexture.QueryInterface<IDXGIResource>();
                    if (!_d3d9Bridge.OpenSharedTexture(_pixelWidth, _pixelHeight, dxgiResource.SharedHandle, out surfacePtr))
                        return false;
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
                return true;
            }
            catch
            {
                _usingD3DImage = false;
                EnsureWriteableBitmapAndStaging(_pixelWidth, _pixelHeight);
                return false;
            }
        }

        public void FallbackToWriteableBitmap()
        {
            _usingD3DImage = false;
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
            bool isPreview = false,
            float previewScale = 1f)
        {
            if (!IsHealthy || _l2WorkRtv == null || _coverageRtv == null) return;
            try
            {
                _context.ClearRenderTargetView(_l2WorkRtv, new Color4(0f, 0f, 0f, 0f));
                BindBasePipelineState(_pixelWidth, _pixelHeight);

                var fullClip = new RawRect(0, 0, _pixelWidth, _pixelHeight);
                bool d2dDirty = false;

                if (items.Count == 0)
                {
                    ReleaseSceneCache();
                }
                else if (sceneVersion >= 0 && EnsureSceneCache(items, sceneVersion))
                {
                    int lod = 0;
                    if (isPreview && _sceneTotalSegmentsLod0 > LodSegmentThreshold)
                    {
                        if (previewScale < 0.35f && _sceneSegSrvLod2 != null) lod = 2;
                        else if (previewScale < 0.65f && _sceneSegSrvLod1 != null) lod = 1;
                    }
                    ID3D11ShaderResourceView activeSegSrv = lod switch
                    {
                        2 => _sceneSegSrvLod2,
                        1 => _sceneSegSrvLod1,
                        _ => _sceneSegSrvLod0
                    };

                    bool sceneBound = false;
                    for (int i = 0; i < _sceneRuns.Count; i++)
                    {
                        SceneRun run = _sceneRuns[i];
                        if (run.IsBatched)
                        {
                            int segOffset = lod switch { 2 => run.Lod2Offset, 1 => run.Lod1Offset, _ => run.Lod0Offset };
                            int segCount = lod switch { 2 => run.Lod2Count, 1 => run.Lod1Count, _ => run.Lod0Count };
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
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] RenderFull 失败: {ex.Message}", LogHelper.LogType.Warning);
                HandleDeviceFailure();
            }
        }

        private bool EnsureSceneCache(IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items, long sceneVersion)
        {
            if (_cachedSceneVersion == sceneVersion && _sceneRuns != null)
                return true;

            ReleaseSceneCache();

            int totalPoints = 0;
            int totalSegsLod0 = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i].Entry;
                if (IsBatchableOpaqueCapsule(entry))
                {
                    totalPoints += entry.Points.Length;
                    totalSegsLod0 += entry.Points.Length - 1;
                }
            }

            if (totalSegsLod0 == 0)
            {
                _sceneRuns = new List<SceneRun>(items.Count);
                for (int i = 0; i < items.Count; i++)
                    _sceneRuns.Add(new SceneRun { IsBatched = false, StrokeIndex = i });
                _sceneTotalSegmentsLod0 = 0;
                _cachedSceneVersion = sceneVersion;
                return true;
            }

            bool buildLod = totalSegsLod0 > LodSegmentThreshold;
            var allPoints = new List<GpuInkPoint>(totalPoints);
            var segsLod0 = new List<GpuSceneSegment>(totalSegsLod0);
            var segsLod1 = buildLod ? new List<GpuSceneSegment>(totalSegsLod0 / 2 + items.Count) : null;
            var segsLod2 = buildLod ? new List<GpuSceneSegment>(totalSegsLod0 / 4 + items.Count) : null;
            var runs = new List<SceneRun>();

            int runStart0 = 0, runStart1 = 0, runStart2 = 0;
            bool inBatchRun = false;

            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i].Entry;
                if (!IsBatchableOpaqueCapsule(entry))
                {
                    if (inBatchRun)
                    {
                        runs.Add(new SceneRun
                        {
                            IsBatched = true,
                            Lod0Offset = runStart0,
                            Lod0Count = segsLod0.Count - runStart0,
                            Lod1Offset = runStart1,
                            Lod1Count = buildLod ? segsLod1.Count - runStart1 : 0,
                            Lod2Offset = runStart2,
                            Lod2Count = buildLod ? segsLod2.Count - runStart2 : 0
                        });
                        inBatchRun = false;
                    }
                    runs.Add(new SceneRun { IsBatched = false, StrokeIndex = i });
                    continue;
                }

                if (!inBatchRun)
                {
                    runStart0 = segsLod0.Count;
                    runStart1 = buildLod ? segsLod1.Count : 0;
                    runStart2 = buildLod ? segsLod2.Count : 0;
                    inBatchRun = true;
                }

                uint basePt = (uint)allPoints.Count;
                GpuInkPoint[] pts = entry.Points;
                for (int p = 0; p < pts.Length; p++)
                    allPoints.Add(pts[p]);

                uint packedColor = PackColorRgba(entry.Color, entry.Opacity);
                int ptCount = pts.Length;
                for (int p = 0; p < ptCount - 1; p++)
                    segsLod0.Add(new GpuSceneSegment(basePt + (uint)p, basePt + (uint)(p + 1), packedColor));

                if (buildLod)
                {
                    AppendStridedSegments(segsLod1, basePt, ptCount, 2, packedColor);
                    AppendStridedSegments(segsLod2, basePt, ptCount, 4, packedColor);
                }
            }

            if (inBatchRun)
            {
                runs.Add(new SceneRun
                {
                    IsBatched = true,
                    Lod0Offset = runStart0,
                    Lod0Count = segsLod0.Count - runStart0,
                    Lod1Offset = runStart1,
                    Lod1Count = buildLod ? segsLod1.Count - runStart1 : 0,
                    Lod2Offset = runStart2,
                    Lod2Count = buildLod ? segsLod2.Count - runStart2 : 0
                });
            }

            (_scenePointBuffer, _scenePointSrv) = CreateImmutableStructuredBuffer(CollectionsMarshal.AsSpan(allPoints));
            (_sceneSegBufferLod0, _sceneSegSrvLod0) = CreateImmutableStructuredBuffer(CollectionsMarshal.AsSpan(segsLod0));
            if (buildLod && segsLod1.Count > 0)
                (_sceneSegBufferLod1, _sceneSegSrvLod1) = CreateImmutableStructuredBuffer(CollectionsMarshal.AsSpan(segsLod1));
            if (buildLod && segsLod2.Count > 0)
                (_sceneSegBufferLod2, _sceneSegSrvLod2) = CreateImmutableStructuredBuffer(CollectionsMarshal.AsSpan(segsLod2));

            _sceneRuns = runs;
            _sceneTotalSegmentsLod0 = segsLod0.Count;
            _cachedSceneVersion = sceneVersion;
            return true;
        }

        private static bool IsBatchableOpaqueCapsule(GpuStrokeCacheEntry entry)
            => entry != null && !entry.IsEmpty && entry.Kind == GpuStrokeKind.RoundCapsule && entry.Opacity >= 0.999f;

        private static uint PackColorRgba(System.Windows.Media.Color color, float opacity)
        {
            uint a = (uint)Math.Clamp((int)Math.Round(opacity * 255f), 0, 255);
            return color.R | ((uint)color.G << 8) | ((uint)color.B << 16) | (a << 24);
        }

        private static void AppendStridedSegments(List<GpuSceneSegment> dst, uint basePt, int ptCount, int stride, uint packedColor)
        {
            int last = ptCount - 1;
            int prev = 0;
            for (int idx = stride; idx < last; idx += stride)
            {
                dst.Add(new GpuSceneSegment(basePt + (uint)prev, basePt + (uint)idx, packedColor));
                prev = idx;
            }
            if (prev < last)
                dst.Add(new GpuSceneSegment(basePt + (uint)prev, basePt + (uint)last, packedColor));
        }

        private unsafe (ID3D11Buffer Buffer, ID3D11ShaderResourceView Srv) CreateImmutableStructuredBuffer<T>(Span<T> data) where T : unmanaged
        {
            int count = data.Length;
            int stride = sizeof(T);
            var desc = new BufferDescription
            {
                ByteWidth = (uint)(count * stride),
                Usage = ResourceUsage.Immutable,
                BindFlags = BindFlags.ShaderResource,
                CPUAccessFlags = CpuAccessFlags.None,
                MiscFlags = ResourceOptionFlags.BufferStructured,
                StructureByteStride = (uint)stride
            };
            ID3D11Buffer buffer;
            fixed (T* p = data)
            {
                buffer = _device.CreateBuffer(desc, new SubresourceData(p));
            }
            var srv = _device.CreateShaderResourceView(buffer, new ShaderResourceViewDescription
            {
                Format = Format.Unknown,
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
            _sceneSegSrvLod2?.Dispose();
            _sceneSegSrvLod2 = null;
            _sceneSegBufferLod2?.Dispose();
            _sceneSegBufferLod2 = null;
            _sceneSegSrvLod1?.Dispose();
            _sceneSegSrvLod1 = null;
            _sceneSegBufferLod1?.Dispose();
            _sceneSegBufferLod1 = null;
            _sceneSegSrvLod0?.Dispose();
            _sceneSegSrvLod0 = null;
            _sceneSegBufferLod0?.Dispose();
            _sceneSegBufferLod0 = null;
            _scenePointSrv?.Dispose();
            _scenePointSrv = null;
            _scenePointBuffer?.Dispose();
            _scenePointBuffer = null;
            _sceneRuns = null;
            _sceneTotalSegmentsLod0 = 0;
            _cachedSceneVersion = -1;
        }

        public void RenderIncrementalAppend(IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> newItems, float dpiX, float dpiY)
        {
            if (!IsHealthy || _l2WorkRtv == null || _coverageRtv == null || newItems.Count == 0) return;
            try
            {
                BindBasePipelineState(_pixelWidth, _pixelHeight);
                var viewTransform = new Vector4(dpiX, dpiY, 0f, 0f);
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

                if (hasDirty)
                    PresentRegion(dirty);
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile($"[GpuInk] RenderIncrementalAppend 失败: {ex.Message}", LogHelper.LogType.Warning);
                HandleDeviceFailure();
            }
        }

        public void RenderDirtyRect(IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> allItems, RawRect dirtyPx, float dpiX, float dpiY)
        {
            if (!IsHealthy || _l2WorkRtv == null || _coverageRtv == null) return;
            dirtyPx = IntersectRect(dirtyPx, new RawRect(0, 0, _pixelWidth, _pixelHeight));
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top) return;

            try
            {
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
                    ViewTransform = viewTransform,
                    ViewTransform2 = viewTransform2,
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
            dirtyPx = IntersectRect(dirtyPx, new RawRect(0, 0, _pixelWidth, _pixelHeight));
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top) return;

            if (_usingD3DImage && _d3dImage != null && _l2PresentTexture != null)
            {
                if (!_d3dImage.IsFrontBufferAvailable)
                {
                    FallbackToWriteableBitmap();
                }
                else
                {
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
                        _d3dImage.AddDirtyRect(new Int32Rect(
                            dirtyPx.Left, dirtyPx.Top,
                            dirtyPx.Right - dirtyPx.Left,
                            dirtyPx.Bottom - dirtyPx.Top));
                    }
                    finally
                    {
                        _d3dImage.Unlock();
                    }
                    return;
                }
            }

            if (_writeableBitmap != null && _stagingTexture != null)
            {
                var box = new Box(dirtyPx.Left, dirtyPx.Top, 0, dirtyPx.Right, dirtyPx.Bottom, 1);
                _context.CopySubresourceRegion(_stagingTexture, 0, (uint)dirtyPx.Left, (uint)dirtyPx.Top, 0, _l2WorkTexture, 0, box);
                CopyStagingToWriteableBitmap(_stagingTexture, _writeableBitmap, dirtyPx);
            }
        }

        private void WaitForGpuCompletionBounded()
        {
            if (_eventQuery == null)
            {
                _context.Flush();
                return;
            }
            _context.End(_eventQuery);
            _context.Flush();

            long startTicks = System.Diagnostics.Stopwatch.GetTimestamp();
            long maxWaitTicks = System.Diagnostics.Stopwatch.Frequency / 10; // 100ms
            unsafe
            {
                int done = 0;
                while (true)
                {
                    Result hr = _context.GetData(_eventQuery, (IntPtr)(&done), sizeof(int), AsyncGetDataFlags.None);
                    if (hr == Result.Ok && done != 0)
                        break;
                    if (System.Diagnostics.Stopwatch.GetTimestamp() - startTicks >= maxWaitTicks)
                        break;
                    Thread.SpinWait(64);
                }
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
                _isHealthy = false;
                return false;
            }
            _deviceLostRecoveryAttempted = true;
            LogHelper.WriteLogToFile("[GpuInk] 尝试从 D3D11 设备异常中恢复...", LogHelper.LogType.Warning);
            int w = _pixelWidth, h = _pixelHeight;
            ReleaseAllResources();
            if (!Initialize())
            {
                _isHealthy = false;
                return false;
            }
            if (w > 0 && h > 0)
                EnsureSurfaceSize(w, h);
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
            DetachD3DImageBackBuffer();
            _usingD3DImage = false;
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
        }

        private void ReleaseAllResources()
        {
            ReleaseSceneCache();
            ReleaseSizeDependentResources();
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
