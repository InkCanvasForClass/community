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
using Vortice.DirectComposition;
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
        private const int DcompTilePixelSize = 256;
        private const int DcompTileMaxResident = 512;
        private const int DcompTileCompactionThreshold = 320;
        private const int DcompTileDefaultLoadBudget = 2;
        private const double DcompTileRefineTimeBudgetMs = 8.0;
        private const double DcompTileRasterRatio = 2.0;
        private const int DcompTileMaxSubdivisionDepth = 20;
        private const int DcompSceneChunkSegmentCount = 64;
        private const double DcompSceneChunkIndexCellSize = 256.0;
        private const int DcompSceneChunkIndexMaxCells = 16;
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

        private sealed class DcompTileEntry
        {
            public int Level;
            public int X;
            public int Y;
            public WpfRect WorldBounds;
            public ID3D11Texture2D Texture;
            public ID3D11ShaderResourceView Srv;
            public bool IsEmpty;
            public long LastUsed;
        }

        private struct DcompTileRunPlan
        {
            public bool IsBatched;
            public int StrokeIndex;
            public int SegmentOffset;
            public int SegmentCount;
            public int GlobalRunOrder;
        }

        private sealed class DcompTilePlan
        {
            public readonly List<GpuSceneSegment> Segments;
            public readonly List<DcompTileRunPlan> Runs;

            public DcompTilePlan(int segmentCapacity = 0, int runCapacity = 0)
            {
                Segments = new List<GpuSceneSegment>(segmentCapacity);
                Runs = new List<DcompTileRunPlan>(runCapacity);
            }
        }

        private readonly struct DcompTileRequest
        {
            public readonly int Level;
            public readonly int X;
            public readonly int Y;
            public readonly double Distance;
            public readonly WpfRect Bounds;

            public DcompTileRequest(
                int level,
                int x,
                int y,
                double distance,
                WpfRect bounds)
            {
                Level = level;
                X = x;
                Y = y;
                Distance = distance;
                Bounds = bounds;
            }
        }

        private readonly struct DcompTileWorkItem
        {
            public readonly int Level;
            public readonly int X;
            public readonly int Y;
            public readonly int Depth;
            public readonly WpfRect Bounds;

            public DcompTileWorkItem(
                int level,
                int x,
                int y,
                int depth,
                WpfRect bounds)
            {
                Level = level;
                X = x;
                Y = y;
                Depth = depth;
                Bounds = bounds;
            }
        }

        internal struct DcompPreviewFrameMetrics
        {
            public long Frame;
            public int TargetLevel;
            public double TargetRasterScale;
            public int ResidentBefore;
            public int ResidentAfter;
            public int ResidentTextures;
            public long ResidentTextureBytes;
            public int LoadedTiles;
            public int UnloadedTiles;
            public int CompactedTiles;
            public int VisibleTiles;
            public int RequestedTiles;
            public int PendingTiles;
            public int PlanCount;
            public int PlansBuilt;
            public long PlanSegments;
            public int TextureAllocations;
            public int CoveredTileSkips;
            public int PresentSkipped;
            public bool CapacityReached;
            public bool CompactionActive;
            public double PrepareMs;
            public double UnloadMs;
            public double RequestMs;
            public double LoadMs;
            public double PlanMs;
            public double TextureCreateMs;
            public double BufferUploadMs;
            public double TileDrawMs;
            public double TileSetupMs;
            public double TileFinalizeMs;
            public double TileCleanupMs;
            public double CompositeMs;
            public double PresentMs;
            public double TotalMs;
        }

        private readonly struct DcompSceneSegmentChunk
        {
            public readonly int SegmentStart;
            public readonly int SegmentCount;
            public readonly WpfRect WorldBounds;

            public DcompSceneSegmentChunk(
                int segmentStart,
                int segmentCount,
                WpfRect worldBounds)
            {
                SegmentStart = segmentStart;
                SegmentCount = segmentCount;
                WorldBounds = worldBounds;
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
        private ID3D11BlendState _destinationOutBlendState;
        private ID3D11RasterizerState _scissorRasterState;
        private ID3D11RasterizerState _noScissorRasterState;
        private ID3D11DepthStencilState _depthStencilState;
        private ID3D11Query _eventQuery;

        private bool _isHardware;
        private bool _useTypedBuffers;
        private bool _useSm4Shaders;
        private bool _supportsMapNoOverwriteOnDynamicBufferSrv;
        private int _bufferHead;
        private const int MaxDeviceRecoveriesPerWindow = 3;
        private const long DeviceRecoveryWindowMs = 60_000;
        private bool _isHealthy;
        private bool _deviceLostRecoveryAttempted;
        private readonly Queue<long> _deviceLostRecoveryTicks = new();
        private bool _disposed;
        private bool _batchingDisabled;
        private bool _d3d9BridgeFailed;
        private bool _presentNeedsFullBlit;
        private bool _batchedPathVerified;
        private bool _singleStrokePathVerified;
        private bool _needsFullRedrawAfterRecovery;
        private string _lastFailureReason;
        private ID3D11Texture2D _probeTexture;
        private double _lastExactRenderMs;
        private double _exactRenderMsEma;

        internal static string LastCreateFailureReason { get; private set; }
        internal string LastFailureReason => _lastFailureReason;
        internal bool IsBatchingDisabled => _batchingDisabled;
        internal bool IsD3D9BridgeFailed => _d3d9BridgeFailed;
        internal bool DeviceLostRecovered => _deviceLostRecoveryAttempted && IsHealthy;
        internal int SceneSegmentCount => _sceneTotalSegmentsLod0;
        internal int SceneSourceSegmentCount => _sceneSourceSegments;
        internal int PreviewSceneSegmentCount => _sceneSegCounts[SceneLodCount - 1];
        internal long CachedSceneVersion => _cachedSceneVersion;
        internal double LastExactRenderMilliseconds => _lastExactRenderMs;
        internal double ExactRenderMillisecondsEma => _exactRenderMsEma;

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
        private GpuSceneSegment[] _sceneExactSegmentData;
        private int _sceneTotalSegmentsLod0;
        private int _sceneSourceSegments;
        private long _sceneCacheBuildCount;
        private long _exactFullRenderGeneration;
        private long _zoomDiagRenderSequence;
        private long _zoomDiagPreviewRenderSequence;
        internal long SceneCacheBuildCount => _sceneCacheBuildCount;
        internal long ExactFullRenderGeneration => _exactFullRenderGeneration;

        // Double-buffered L2 target:
        // _l2WorkTexture is the private offscreen target where all clears/draws happen.
        // _l2PresentTexture is shared with D3D9Ex/D3DImage and updated via atomic blit inside Lock/Unlock
        // so DWM never samples a cleared or half-rendered frame.
        private int _pixelWidth;
        private int _pixelHeight;
        private ID3D11Texture2D _l2WorkTexture;
        private ID3D11RenderTargetView _l2WorkRtv;
        private ID3D11ShaderResourceView _l2WorkSrv;
        private ID3D11Texture2D _l2PresentTexture;
        private ID3D11Texture2D _coverageTexture;
        private ID3D11RenderTargetView _coverageRtv;
        private ID3D11ShaderResourceView _coverageSrv;
        private ID3D11Texture2D _stagingTexture;
        private ID3D11Texture2D _dcompWorldPreviewTexture;
        private ID3D11ShaderResourceView _dcompWorldPreviewSrv;
        private WpfRect _dcompWorldPreviewBounds = WpfRect.Empty;
        private long _dcompWorldPreviewSceneVersion = -1;
        private long _dcompWorldPreviewBuildCount;
        private readonly Dictionary<(int Level, int X, int Y), DcompTileEntry> _dcompTiles = new();
        private readonly Dictionary<(int Level, int X, int Y), double>
            _dcompTileCoverage = new();
        private readonly Dictionary<(int Level, int X, int Y), DcompTilePlan> _dcompTilePlans = new();
        private readonly List<int> _dcompPlanChunkScratch = new(256);
        private readonly List<int> _dcompPlanSegmentScratch = new(1024);
        private int _dcompTileMinResidentLevel = int.MaxValue;
        private int _dcompTileCompactionLevel = int.MinValue;
        private DcompSceneSegmentChunk[] _sceneExactSegmentChunks =
            Array.Empty<DcompSceneSegmentChunk>();
        private Dictionary<(int X, int Y), List<int>> _sceneChunkSpatialIndex = new();
        private List<int> _sceneChunkSpatialOverflow = new();
        private int[] _sceneChunkSeen = Array.Empty<int>();
        private int _sceneChunkSeenStamp;
        private Vector4[] _sceneExactSegmentBounds = Array.Empty<Vector4>();
        private long _dcompTileSceneVersion = -1;
        private long _dcompTileUseClock;
        private long _dcompTileBuildCount;
        private long _dcompTileUnloadCount;
        private long _dcompTileCompactedCount;
        private double _lastDcompTilePlanMilliseconds;
        private double _maxDcompTilePlanMilliseconds;
        private double _lastDcompSceneIndexMilliseconds;
        private double _dcompTileDpiX = 1.0;
        private double _dcompTileDpiY = 1.0;
        private bool _dcompTileDpiValid;
        private int _directCompositionCoveredTileSkipCount;
        private int _directCompositionPendingTileCount;
        private bool _directCompositionTileCapacityReached;
        private long _dcompPreviewFrameSequence;
        private DcompPreviewFrameMetrics _lastDcompPreviewMetrics;

        // Presentation: DirectComposition swap chain (Windows 8+), D3D9Ex -> D3DImage,
        // or WriteableBitmap (fallback). DComp keeps the ink on one D3D11 device and
        // avoids the shared-texture D3D9/WPF/DWM bridge.
        private GpuInkDCompPresenter _dcompPresenter;
        private GpuInkHwndSwapChainPresenter _hwndPresenter;
        private string _lastDirectCompositionFailure = string.Empty;
        private IntPtr _dcompOwnerHwnd;
        private IntPtr _hwndOwnerHwnd;
        private bool _nativeCompositionLayoutActive;
        private bool _preferDComp;
        private bool _usingDComp;
        private bool _preferHwndPresentation;
        private bool _usingHwndPresentation;
        private bool _hasNativeBackground;
        private Color4 _nativeBackgroundColor = new Color4(0f, 0f, 0f, 0f);
        private int _nativeBackgroundPattern;
        private double _nativeBackgroundDpiX = 1.0;
        private double _nativeBackgroundDpiY = 1.0;
        private bool _nativeBackgroundUsesBitmap;
        private byte[] _nativeBackgroundBitmapPixels;
        private int _nativeBackgroundBitmapWidth;
        private int _nativeBackgroundBitmapHeight;
        private int _dcompBoundsX;
        private int _dcompBoundsY;
        private int _dcompBoundsWidth = 1;
        private int _dcompBoundsHeight = 1;
        private int _dcompClientOffsetX;
        private int _dcompClientOffsetY;
        private bool _dcompBoundsSet;
        private bool _dcompDesiredVisible;
        private Matrix? _pendingDcompTransformAfterPresent;
        private double _pendingDcompDpiX = 1.0;
        private double _pendingDcompDpiY = 1.0;
        private bool _restoreDcompSelectionAfterNextPresent;
        private GpuDCompHandoffTransaction _pendingDcompWetInkHandoff;
        private ID3D11RenderTargetView _dcompBackBufferRtv;
        private long _dcompBackBufferRtvGeneration = -1;
        private ID3D11Texture2D _dcompSelectionBaseTexture;
        private ID3D11ShaderResourceView _dcompSelectionBaseSrv;
        private ID3D11Texture2D _dcompSelectionSelectedTexture;
        private ID3D11ShaderResourceView _dcompSelectionSelectedSrv;
        private WpfRect _dcompSelectionBaseBounds;
        private WpfRect _dcompSelectionSelectedBounds;
        private int _dcompSelectionBasePixelWidth;
        private int _dcompSelectionBasePixelHeight;
        private int _dcompSelectionSelectedPixelWidth;
        private int _dcompSelectionSelectedPixelHeight;
        private bool _dcompSelectionPreviewActive;
        private RawRect _dcompLiveLastBoundsPx;
        private bool _dcompLiveLastBoundsValid;
        private bool _dcompLiveAccumValid;
        private RawRect _dcompLiveBackBufferDirtyPx;
        private bool _dcompLiveBackBufferDirtyValid;
        private readonly Dictionary<Stroke, int> _dcompLiveDrawnPointCounts = new();
        private ID3D11Texture2D _liveCompositeTexture;
        private ID3D11RenderTargetView _liveCompositeRtv;
        private RawRect _nonDcompLiveLastBoundsPx;
        private bool _nonDcompLiveLastBoundsValid;
        private RawRect[] _dcompExclusionRects = Array.Empty<RawRect>();
        private D3D9ExSharedSurfaceBridge _d3d9Bridge;
        private D3DImage _d3dImage;
        private bool _usingD3DImage;
        private WriteableBitmap _writeableBitmap;

        // Lazy Direct2D1 fallback for FilledGlyphStroke / custom Stroke subclasses
        private ID2D1Factory _d2dFactory;
        private ID2D1RenderTarget _d2dL2Target;
        private ID3D11SamplerState _previewSampler;
        private ID3D11SamplerState _tileClampSampler;

        public bool IsHealthy => !_disposed && _isHealthy;
        public bool IsHardware => _isHardware;
        internal bool UsingTypedBuffers => _useTypedBuffers;
        public bool UsingD3DImage => _usingD3DImage && _d3dImage != null;
        internal bool UsingDirectComposition =>
            _usingDComp && _dcompPresenter != null;
        internal bool UsingNativeHwndPresentation =>
            _usingHwndPresentation && _hwndPresenter != null;
        internal bool UsingNativeComposition =>
            UsingDirectComposition || UsingNativeHwndPresentation;
        /// <summary>
        /// 原生下垫布局是否仍有效。清空墨迹会释放当前 presenter，之后需要重建；
        /// 该状态不能跟着 presenter 一起掉，否则下垫 HWND 会被误判为已回退并销毁。
        /// </summary>
        internal bool UsingNativeCompositionLayout =>
            _nativeCompositionLayoutActive;
        internal bool PresentDirectCompositionVideoFrame(
            IntPtr sharedHandle,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight)
        {
            if (!UsingDirectComposition)
                return false;
            bool presented = _dcompPresenter.PresentVideoFrame(
                sharedHandle, sourceWidth, sourceHeight, outputWidth, outputHeight);
            if (!presented && !string.IsNullOrWhiteSpace(_dcompPresenter.LastFailure))
                _lastFailureReason = _dcompPresenter.LastFailure;
            return presented;
        }
        internal bool CanRenderNativeVideoPreview =>
            (UsingDirectComposition && _dcompPresenter != null)
            || (UsingNativeHwndPresentation && _hwndPresenter != null);
        internal bool PresentNativeVideoFrame(
            IntPtr sharedHandle,
            int sourceWidth,
            int sourceHeight,
            int outputWidth,
            int outputHeight)
        {
            if (UsingDirectComposition)
                return PresentDirectCompositionVideoFrame(
                    sharedHandle, sourceWidth, sourceHeight,
                    outputWidth, outputHeight);
            if (!UsingNativeHwndPresentation)
                return false;
            bool presented = _hwndPresenter.PresentVideoFrame(
                sharedHandle, sourceWidth, sourceHeight,
                outputWidth, outputHeight);
            if (!presented && !string.IsNullOrWhiteSpace(_hwndPresenter.LastFailure))
                _lastFailureReason = _hwndPresenter.LastFailure;
            return presented;
        }
        internal bool PresentNativeVideoFrame(
            IntPtr bgrxBuffer,
            int sourceWidth,
            int sourceHeight,
            int sourceStride,
            int outputWidth,
            int outputHeight)
            => PresentNativeVideoFrame(
                bgrxBuffer,
                sourceWidth,
                sourceHeight,
                sourceStride,
                GpuVideoPixelFormat.Bgrx32,
                topDown: true,
                outputWidth,
                outputHeight);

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
            if (format == GpuVideoPixelFormat.Unknown)
                return false;
            if (UsingDirectComposition)
            {
                bool presented = _dcompPresenter.PresentVideoFrame(
                    buffer, sourceWidth, sourceHeight, sourceStride,
                    format, topDown,
                    outputWidth, outputHeight);
                if (!presented && !string.IsNullOrWhiteSpace(_dcompPresenter.LastFailure))
                    _lastFailureReason = _dcompPresenter.LastFailure;
                return presented;
            }
            if (!UsingNativeHwndPresentation)
                return false;
            bool hwndPresented = _hwndPresenter.PresentVideoFrame(
                buffer, sourceWidth, sourceHeight, sourceStride,
                format, topDown,
                outputWidth, outputHeight);
            if (!hwndPresented && !string.IsNullOrWhiteSpace(_hwndPresenter.LastFailure))
                _lastFailureReason = _hwndPresenter.LastFailure;
            return hwndPresented;
        }
        internal bool SetDirectCompositionVideoVisible(bool visible)
            => UsingDirectComposition && _dcompPresenter.SetVideoVisible(visible);
        internal bool SetNativeVideoVisible(bool visible)
        {
            if (UsingDirectComposition)
                return SetDirectCompositionVideoVisible(visible);
            return UsingNativeHwndPresentation
                   && _hwndPresenter.SetVideoVisible(visible);
        }
        internal bool SetDirectCompositionVideoTransform(Matrix3x2 physicalTransform)
            => UsingDirectComposition && _dcompPresenter.SetVideoTransform(physicalTransform);
        internal bool SetNativeVideoTransform(Matrix3x2 physicalTransform)
        {
            if (UsingDirectComposition)
                return SetDirectCompositionVideoTransform(physicalTransform);
            return UsingNativeHwndPresentation
                   && _hwndPresenter.SetVideoTransform(physicalTransform);
        }
        internal void ClearDirectCompositionVideo()
            => _dcompPresenter?.ClearVideo();
        internal void ClearNativeVideo()
        {
            if (UsingDirectComposition)
            {
                _dcompPresenter?.ClearVideo();
                return;
            }
            if (UsingNativeHwndPresentation)
            {
                _hwndPresenter?.ClearVideo();
                _hwndPresenter?.RefreshVideoPresentation();
            }
        }
        internal bool RefreshNativeVideoPresentation()
            => !UsingNativeHwndPresentation
               || _hwndPresenter?.RefreshVideoPresentation() == true;
        internal System.Windows.Media.Imaging.BitmapSource CaptureDirectCompositionVideoFrame()
            => UsingDirectComposition ? _dcompPresenter.CaptureVideoFrame() : null;
        internal System.Windows.Media.Imaging.BitmapSource CaptureDirectCompositionVideoOutputFrame()
            => UsingDirectComposition ? _dcompPresenter.CaptureVideoOutputFrame() : null;
        internal System.Windows.Media.Imaging.BitmapSource CaptureNativeVideoFrame()
            => UsingDirectComposition
                ? _dcompPresenter?.CaptureVideoFrame()
                : UsingNativeHwndPresentation
                    ? _hwndPresenter?.CaptureVideoFrame()
                    : null;
        internal System.Windows.Media.Imaging.BitmapSource CaptureNativeVideoOutputFrame()
            => UsingDirectComposition
                ? _dcompPresenter?.CaptureVideoOutputFrame()
                : UsingNativeHwndPresentation
                    ? _hwndPresenter?.CaptureVideoOutputFrame()
                    : null;
        internal bool UsesDirectCompositionLayout => _preferDComp;
        internal IntPtr DirectCompositionTargetHandle =>
            UsingDirectComposition ? _dcompPresenter.TargetHwnd : IntPtr.Zero;
        internal IntPtr NativeCompositionTargetHandle =>
            UsingDirectComposition
                ? _dcompPresenter.TargetHwnd
                : UsingNativeHwndPresentation
                    ? _hwndPresenter.TargetHwnd
                    : IntPtr.Zero;
        internal IDCompositionDevice DirectCompositionDevice =>
            UsingDirectComposition ? _dcompPresenter?.CompositionDevice : null;
        internal IDCompositionDevice3 DirectCompositionDevice3 =>
            UsingDirectComposition ? _dcompPresenter?.CompositionDevice3 : null;
        internal IDCompositionVisual DirectCompositionWetInkHost =>
            UsingDirectComposition ? _dcompPresenter?.WetInkVisualHost : null;
        internal bool DirectCompositionCanvasContentCleared =>
            UsingDirectComposition && _dcompPresenter.IsCanvasContentCleared;
        internal bool SetDirectCompositionBackground(Color4 color)
            => UsingDirectComposition && _dcompPresenter != null
               && _dcompPresenter.SetBackgroundColor(color);
        internal bool SetNativeCompositionBackground(
            Color4 color,
            int pattern = 0,
            double dpiX = 1.0,
            double dpiY = 1.0)
        {
            pattern = pattern == 1 ? 1 : pattern == 2 ? 2 : 0;
            dpiX = double.IsFinite(dpiX) && dpiX > 0 ? dpiX : 1.0;
            dpiY = double.IsFinite(dpiY) && dpiY > 0 ? dpiY : 1.0;
            _hasNativeBackground = true;
            _nativeBackgroundColor = color;
            _nativeBackgroundPattern = pattern;
            _nativeBackgroundDpiX = dpiX;
            _nativeBackgroundDpiY = dpiY;
            _nativeBackgroundUsesBitmap = false;
            _nativeBackgroundBitmapPixels = null;

            if (UsingDirectComposition)
            {
                return _dcompPresenter?.SetBackground(
                    color, pattern, dpiX, dpiY) == true;
            }
            if (UsingNativeHwndPresentation)
            {
                bool applied = _hwndPresenter?.SetBackground(
                    color, pattern, dpiX, dpiY) == true;
                if (applied && _l2WorkTexture != null && _pixelWidth > 0 && _pixelHeight > 0)
                {
                    _presentNeedsFullBlit = true;
                    PresentSourceTextureRegion(
                        _l2WorkTexture,
                        new RawRect(0, 0, _pixelWidth, _pixelHeight));
                }
                return applied;
            }
            return false;
        }

        internal bool SetNativeCompositionBackgroundBitmap(
            byte[] pixels,
            int pixelWidth,
            int pixelHeight)
        {
            if (pixels == null || pixelWidth <= 0 || pixelHeight <= 0
                || pixels.Length < checked(pixelWidth * pixelHeight * 4))
            {
                return false;
            }

            _hasNativeBackground = true;
            _nativeBackgroundUsesBitmap = true;
            _nativeBackgroundBitmapPixels = pixels;
            _nativeBackgroundBitmapWidth = pixelWidth;
            _nativeBackgroundBitmapHeight = pixelHeight;
            if (UsingDirectComposition)
            {
                return _dcompPresenter?.SetBackgroundBitmap(
                    pixels, pixelWidth, pixelHeight) == true;
            }
            if (UsingNativeHwndPresentation)
            {
                bool applied = _hwndPresenter?.SetBackgroundBitmap(
                    pixels, pixelWidth, pixelHeight) == true;
                if (applied && _l2WorkTexture != null
                    && _pixelWidth > 0 && _pixelHeight > 0)
                {
                    _presentNeedsFullBlit = true;
                    PresentSourceTextureRegion(
                        _l2WorkTexture,
                        new RawRect(0, 0, _pixelWidth, _pixelHeight));
                }
                return applied;
            }
            return false;
        }
        internal bool EnsureDirectCompositionRootAttached()
            => UsingDirectComposition
               && _dcompPresenter?.EnsureCompositionRootAttached() == true;
        internal long DirectCompositionPresentCount =>
            _dcompPresenter?.PresentCount ?? 0;
        internal long DirectCompositionHandoffCount =>
            _dcompPresenter?.HandoffCount ?? 0;
        internal long DirectCompositionPresenterInstance =>
            UsingDirectComposition ? _dcompPresenter.InstanceId : 0;
        internal long DirectCompositionWorldPreviewBuildCount => _dcompWorldPreviewBuildCount;
        internal WpfRect DirectCompositionWorldPreviewBounds => _dcompWorldPreviewBounds;
        internal bool HasDirectCompositionWorldPreview =>
            _dcompWorldPreviewTexture != null && _dcompWorldPreviewSrv != null;
        internal int DirectCompositionResidentTileCount => _dcompTiles.Count;
        internal int DirectCompositionPendingTileCount => _directCompositionPendingTileCount;
        internal bool DirectCompositionTileCapacityReached =>
            _directCompositionTileCapacityReached;
        internal DcompPreviewFrameMetrics LastDirectCompositionPreviewMetrics =>
            _lastDcompPreviewMetrics;
        internal int DirectCompositionCoveredTileSkipCount =>
            _directCompositionCoveredTileSkipCount;
        internal int DirectCompositionTilePlanCount => _dcompTilePlans.Count;
        internal long DirectCompositionTileBuildCount => _dcompTileBuildCount;
        internal long DirectCompositionTileUnloadCount => _dcompTileUnloadCount;
        internal long DirectCompositionCompactedTileCount =>
            _dcompTileCompactedCount;
        internal double LastDirectCompositionTilePlanMilliseconds =>
            _lastDcompTilePlanMilliseconds;
        internal double MaxDirectCompositionTilePlanMilliseconds =>
            _maxDcompTilePlanMilliseconds;
        internal double LastDirectCompositionSceneIndexMilliseconds =>
            _lastDcompSceneIndexMilliseconds;
        internal int DirectCompositionSceneChunkCount =>
            _sceneExactSegmentChunks.Length;
        internal int DirectCompositionSceneChunkIndexCellCount =>
            _sceneChunkSpatialIndex.Count;
        internal int DirectCompositionSceneChunkIndexOverflowCount =>
            _sceneChunkSpatialOverflow.Count;
        internal int DirectCompositionTilePixelSize => DcompTilePixelSize;
        internal int DirectCompositionTileCount =>
            _dcompPresenter?.CanvasTileCount ?? 0;

        internal (int Level, int X, int Y)[] GetDirectCompositionResidentTileKeys()
        {
            var keys = new (int Level, int X, int Y)[_dcompTiles.Count];
            int index = 0;
            foreach (var pair in _dcompTiles)
                keys[index++] = pair.Key;
            return keys;
        }
        internal Matrix3x2 DirectCompositionVisualTransform =>
            _dcompPresenter?.AppliedTransform ?? Matrix3x2.Identity;
        internal bool DirectCompositionSelectionPreviewActive =>
            _dcompSelectionPreviewActive;
        internal bool IsDirectCompositionVisible =>
            _dcompPresenter?.IsVisible == true;
        internal bool HasActiveLiveOverlay =>
            _dcompLiveLastBoundsValid || _nonDcompLiveLastBoundsValid;
        internal bool LastDirectCompositionLivePresentWasSkipped =>
            _dcompPresenter?.LastPresentWasSkipped == true;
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
        internal string LastDirectCompositionFailure =>
            _lastDirectCompositionFailure;

        internal string DescribeVideoMemory()
        {
            try
            {
                ID3D11Device device = _device;
                if (device == null)
                    return GpuMemoryDiagnostics.Describe();

                using IDXGIDevice dxgiDevice = device.QueryInterface<IDXGIDevice>();
                using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                return GpuMemoryDiagnostics.Describe(adapter);
            }
            catch
            {
                return GpuMemoryDiagnostics.Describe();
            }
        }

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
            string presentText = UsingDirectComposition && _pixelWidth > 0
                ? "DirectComposition"
                : UsingNativeHwndPresentation && _pixelWidth > 0
                    ? "HWND D3D11 SwapChain"
                : UsingD3DImage
                    ? "D3DImage"
                    : _pixelWidth <= 0 && _preferDComp && _isHardware
                        && _dcompPresenter != null
                        ? "DirectComposition(待命)"
                        : _pixelWidth <= 0 && _preferHwndPresentation
                            && _hwndPresenter != null
                            ? "HWND D3D11(待命)"
                        : _pixelWidth <= 0 && _isHardware && !PreferWriteableBitmapPresent && !_d3d9BridgeFailed && _d3dImage != null
                            ? "D3DImage(待命)"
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
        /// 呈现路径偏好。Windows 7 固定使用 WriteableBitmap：它没有 DirectComposition，
        /// D3D9Ex/D3DImage 共享表面又在窗口/DPI/全屏变化后容易失效并带来额外 DWM 合成开销。
        /// Windows 8+ 默认走 DComp；INKCANVAS_GPU_INK_PRESENT=dcomp|d3dimage|bitmap 可覆盖。
        /// </summary>
        internal static bool PreferWriteableBitmapPresent { get; set; } = ResolvePreferWriteableBitmapPresent();

        /// <summary>
        /// Windows 8+ prefers a composition swap chain so dry ink is presented by the
        /// app's D3D11 device instead of being relayed through D3D9Ex and WPF D3DImage.
        /// INKCANVAS_GPU_INK_PRESENT=dcomp|d3dimage|bitmap can override the choice.
        /// </summary>
        internal static bool PreferDirectCompositionPresent { get; set; } =
            ResolvePreferDirectCompositionPresent();

        /// <summary>
        /// 原生 Win32 下层窗优先使用 D3D11 交换链。Windows 7 没有 DirectComposition，
        /// 但仍可通过 HWND swap chain 呈现 D3D11 干墨；显式选择旧 WPF 呈现时可关闭。
        /// </summary>
        internal static bool PreferNativeHwndPresentation { get; set; } =
            ResolvePreferNativeHwndPresentation();

        internal static void ApplyDryInkPresenterPreference(
            DryInkPresentationBackend preference,
            bool respectEnvironmentOverride = true)
        {
            if (respectEnvironmentOverride
                && !string.IsNullOrWhiteSpace(
                    Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_PRESENT")))
            {
                return;
            }

            Version os = Environment.OSVersion.Version;
            bool windows7 = os != null && os.Major == 6 && os.Minor == 1;
            bool windows8OrNewer = os == null || os >= new Version(6, 2);
            bool windows7OrNewer = os == null || os >= new Version(6, 1);

            switch (preference)
            {
                case DryInkPresentationBackend.WpfFallback:
                    PreferWriteableBitmapPresent = windows7;
                    PreferDirectCompositionPresent = false;
                    PreferNativeHwndPresentation = false;
                    break;
                case DryInkPresentationBackend.HwndSwapChain:
                case DryInkPresentationBackend.LayeredWindow:
                    PreferWriteableBitmapPresent = windows7;
                    PreferDirectCompositionPresent = false;
                    PreferNativeHwndPresentation = windows7OrNewer;
                    break;
                case DryInkPresentationBackend.DirectComposition:
                    PreferWriteableBitmapPresent = windows7;
                    PreferDirectCompositionPresent = windows8OrNewer;
                    PreferNativeHwndPresentation = windows7OrNewer;
                    break;
                default:
                    PreferWriteableBitmapPresent =
                        ResolvePreferWriteableBitmapPresentFor(os, null);
                    PreferDirectCompositionPresent =
                        ResolvePreferDirectCompositionPresentFor(os, null);
                    PreferNativeHwndPresentation =
                        ResolvePreferNativeHwndPresentationFor(os, null);
                    break;
            }
        }

        private static bool ResolvePreferWriteableBitmapPresent()
        {
            string mode = null;
            try
            {
                mode = Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_PRESENT");
            }
            catch
            {
                mode = null;
            }
            return ResolvePreferWriteableBitmapPresentFor(Environment.OSVersion.Version, mode);
        }

        internal static bool ResolvePreferWriteableBitmapPresentFor(Version os, string mode)
        {
            // Windows 7 must not use the D3D9Ex -> WPF D3DImage bridge: its shared
            // surface is fragile across window/DPI changes and adds an extra DWM copy.
            // Keep the dirty-rect WriteableBitmap path as the only Win7 presentation.
            if (string.Equals(mode, "hwnd", StringComparison.OrdinalIgnoreCase)) return true;
            if (os != null && os.Major == 6 && os.Minor == 1) return true;
            if (string.Equals(mode, "d3dimage", StringComparison.OrdinalIgnoreCase)) return false;
            if (string.Equals(mode, "bitmap", StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static bool ResolvePreferDirectCompositionPresent()
        {
            string mode = null;
            try
            {
                mode = Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_PRESENT");
            }
            catch
            {
                mode = null;
            }
            return ResolvePreferDirectCompositionPresentFor(Environment.OSVersion.Version, mode);
        }

        internal static bool ResolvePreferDirectCompositionPresentFor(Version os, string mode)
        {
            if (os == null || os < new Version(6, 2))
                return false;
            if (string.Equals(mode, "hwnd", StringComparison.OrdinalIgnoreCase))
                return false;
            if (string.Equals(mode, "dcomp", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(mode, "d3dimage", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "bitmap", StringComparison.OrdinalIgnoreCase))
                return false;
            return true;
        }

        private static bool ResolvePreferNativeHwndPresentation()
        {
            string mode = null;
            try
            {
                mode = Environment.GetEnvironmentVariable("INKCANVAS_GPU_INK_PRESENT");
            }
            catch
            {
                mode = null;
            }
            return ResolvePreferNativeHwndPresentationFor(Environment.OSVersion.Version, mode);
        }

        internal static bool ResolvePreferNativeHwndPresentationFor(Version os, string mode)
        {
            if (os == null || os < new Version(6, 1))
                return false;
            if (string.Equals(mode, "d3dimage", StringComparison.OrdinalIgnoreCase)
                || string.Equals(mode, "bitmap", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
            return true;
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

            // Premultiplied destination-out onto L2 / live composite surface (UInk 1.1 Erase Ink):
            // DstRGB' = (1 - SrcA) * DstRGB, DstA' = (1 - SrcA) * DstA.
            blendDesc = new D3D11BlendDescription();
            blendDesc.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.Zero,
                DestinationBlend = Blend.InverseSourceAlpha,
                BlendOperation = D3D11BlendOperation.Add,
                SourceBlendAlpha = Blend.Zero,
                DestinationBlendAlpha = Blend.InverseSourceAlpha,
                BlendOperationAlpha = D3D11BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All
            };
            _destinationOutBlendState = _device.CreateBlendState(blendDesc);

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

            _previewSampler = _device.CreateSamplerState(new SamplerDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Border,
                AddressV = TextureAddressMode.Border,
                AddressW = TextureAddressMode.Border,
                MipLODBias = 0f,
                MaxAnisotropy = 1,
                ComparisonFunc = ComparisonFunction.Never,
                BorderColor = new Color4(0f, 0f, 0f, 0f),
                MinLOD = 0f,
                MaxLOD = float.MaxValue
            });

            _tileClampSampler = _device.CreateSamplerState(new SamplerDescription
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

            _eventQuery = _device.CreateQuery(new QueryDescription { QueryType = QueryType.Event });

            if (!preserveD3D9Failure)
                _d3d9BridgeFailed = false;
            _presentNeedsFullBlit = true;
            _usingD3DImage = false;
            _usingDComp = false;
            // Keep the WPF image object stable so the host can subscribe to
            // IsFrontBufferAvailableChanged before the first surface is created.
            // Windows 7 never creates the D3D9Ex bridge, so it skips D3DImage entirely.
            if (!PreferWriteableBitmapPresent)
                _d3dImage ??= _isHardware ? new SnapshotD3DImage() : null;

            _bufferHead = 0;
            _isHealthy = true;
            return true;
        }

        internal bool TryEnableDirectComposition(IntPtr ownerHwnd)
        {
            if (_disposed || !_isHardware || PreferWriteableBitmapPresent
                || !PreferDirectCompositionPresent || ownerHwnd == IntPtr.Zero)
                return false;

            _dcompOwnerHwnd = ownerHwnd;
            _preferDComp = true;
            if (_dcompPresenter != null)
                return true;
            if (!TryCreateDCompPresenter())
            {
                _preferDComp = false;
                return false;
            }

            // DComp is now the primary path; do not retain D3D9 resources.
            _d3d9Bridge?.Dispose();
            _d3d9Bridge = null;
            LogHelper.WriteLogToFile(
                "[GpuInk] 已启用 DirectComposition 呈现路径（D3D11 -> composition swap chain -> DWM，绕过 WPF D3DImage）",
                LogHelper.LogType.Info);
            return true;
        }

        /// <summary>
        /// Attaches D3D11 dry ink to a native lower-layer HWND. Windows 8+ takes the
        /// DirectComposition route when available; Windows 7 and DComp failures use
        /// an HWND swap chain on the same window instead of returning to WPF bitmap.
        /// </summary>
        internal bool TryEnableNativePresentation(IntPtr ownerHwnd)
        {
            if (_disposed || !_isHardware || ownerHwnd == IntPtr.Zero)
                return false;

            _hwndOwnerHwnd = ownerHwnd;
            if (PreferDirectCompositionPresent
                && TryEnableDirectComposition(ownerHwnd))
            {
                _nativeCompositionLayoutActive = true;
                return true;
            }

            bool enabled = TryEnableHwndPresentation(ownerHwnd);
            _nativeCompositionLayoutActive = enabled;
            return enabled;
        }

        private bool TryEnableHwndPresentation(IntPtr ownerHwnd)
        {
            if (_disposed || !_isHardware || !PreferNativeHwndPresentation
                || ownerHwnd == IntPtr.Zero)
                return false;

            _hwndOwnerHwnd = ownerHwnd;
            _preferHwndPresentation = true;
            if (_hwndPresenter == null)
            {
                _hwndPresenter = GpuInkHwndSwapChainPresenter.TryCreate(
                    _hwndOwnerHwnd, _device, _context);
            }
            if (_hwndPresenter == null)
            {
                _usingHwndPresentation = false;
                _preferHwndPresentation = false;
                LogHelper.WriteLogToFile(
                    "[GpuInk] HWND D3D11 呈现器创建失败，回退 D3DImage/WriteableBitmap",
                    LogHelper.LogType.Warning);
                return false;
            }

            _usingHwndPresentation = true;
            if (_hasNativeBackground)
            {
                if (_nativeBackgroundUsesBitmap)
                {
                    _hwndPresenter.SetBackgroundBitmap(
                        _nativeBackgroundBitmapPixels,
                        _nativeBackgroundBitmapWidth,
                        _nativeBackgroundBitmapHeight);
                }
                else
                {
                    _hwndPresenter.SetBackground(
                        _nativeBackgroundColor,
                        _nativeBackgroundPattern,
                        _nativeBackgroundDpiX,
                        _nativeBackgroundDpiY);
                }
            }
            _d3d9Bridge?.Dispose();
            _d3d9Bridge = null;
            LogHelper.WriteLogToFile(
                "[GpuInk] 已启用原生 HWND D3D11 呈现路径（D3D11 -> HWND swap chain -> DWM）",
                LogHelper.LogType.Info);
            return true;
        }

        private bool TryCreateDCompPresenter()
        {
            if (!_preferDComp || _dcompOwnerHwnd == IntPtr.Zero
                || _device == null || _context == null || !_isHardware)
                return false;

            if (_dcompPresenter == null)
            {
                _dcompPresenter = GpuInkDCompPresenter.TryCreate(
                    _dcompOwnerHwnd,
                    _device,
                    _context,
                    _dcompBoundsX,
                    _dcompBoundsY,
                    _dcompBoundsWidth,
                    _dcompBoundsHeight);
            }
            if (_dcompPresenter == null)
            {
                _usingDComp = false;
                LogHelper.WriteLogToFile(
                    "[GpuInk] DirectComposition 呈现器创建失败，回退 D3DImage/WriteableBitmap",
                    LogHelper.LogType.Warning);
                return false;
            }

            if (_dcompBoundsSet)
                _dcompPresenter.SetBounds(
                    _dcompBoundsX,
                    _dcompBoundsY,
                    _dcompBoundsWidth,
                    _dcompBoundsHeight,
                    _dcompClientOffsetX,
                    _dcompClientOffsetY);
            _dcompPresenter.SetExclusionRects(_dcompExclusionRects);
            _dcompPresenter.SetVisible(_dcompDesiredVisible);
            _usingDComp = true;
            _pendingDcompTransformAfterPresent = null;
            _restoreDcompSelectionAfterNextPresent = false;
            return true;
        }

        internal void UpdateDirectCompositionBounds(
            int x,
            int y,
            int width,
            int height,
            int clientOffsetX = 0,
            int clientOffsetY = 0)
        {
            _dcompBoundsX = x;
            _dcompBoundsY = y;
            _dcompBoundsWidth = Math.Max(1, width);
            _dcompBoundsHeight = Math.Max(1, height);
            _dcompClientOffsetX = clientOffsetX;
            _dcompClientOffsetY = clientOffsetY;
            _dcompBoundsSet = true;
            _dcompPresenter?.SetBounds(
                _dcompBoundsX,
                _dcompBoundsY,
                _dcompBoundsWidth,
                _dcompBoundsHeight,
                _dcompClientOffsetX,
                _dcompClientOffsetY);
        }

        internal void UpdateDirectCompositionExclusions(IReadOnlyList<RawRect> screenRects)
        {
            if (screenRects == null || screenRects.Count == 0)
            {
                _dcompExclusionRects = Array.Empty<RawRect>();
            }
            else
            {
                var copy = new RawRect[screenRects.Count];
                for (int i = 0; i < screenRects.Count; i++)
                    copy[i] = screenRects[i];
                _dcompExclusionRects = copy;
            }
            _dcompPresenter?.SetExclusionRects(_dcompExclusionRects);
        }

        internal void SetDirectCompositionVisible(bool visible)
        {
            _dcompDesiredVisible = visible;
            if (_dcompPresenter != null)
                _dcompPresenter.SetVisible(visible);
        }

        internal bool SetDirectCompositionTransform(Matrix dipTransform, double dpiX, double dpiY)
        {
            if (!UsingDirectComposition || _dcompPresenter == null)
                return false;
            return _dcompPresenter.SetTransform(dipTransform, dpiX, dpiY);
        }

        internal void SetDirectCompositionTransformAfterNextPresent(
            Matrix transform,
            double dpiX,
            double dpiY)
        {
            _pendingDcompTransformAfterPresent = transform;
            _pendingDcompDpiX = dpiX > 0 ? dpiX : 1.0;
            _pendingDcompDpiY = dpiY > 0 ? dpiY : 1.0;
        }

        internal void RequestDirectCompositionSelectionRestoreAfterNextPresent()
        {
            _restoreDcompSelectionAfterNextPresent = true;
        }

        internal GpuDCompHandoffTransaction ArmDirectCompositionWetInkHandoff(
            Action beforeCommit,
            Action rollback,
            Action afterCommit = null)
        {
            if (!UsingDirectComposition || _dcompPresenter == null)
                return null;

            _pendingDcompWetInkHandoff?.Cancel();
            var transaction = new GpuDCompHandoffTransaction(beforeCommit, rollback, afterCommit);
            _pendingDcompWetInkHandoff = transaction;
            return transaction;
        }

        internal void CancelDirectCompositionWetInkHandoff(GpuDCompHandoffTransaction transaction)
        {
            if (transaction == null)
                return;
            if (ReferenceEquals(_pendingDcompWetInkHandoff, transaction))
                _pendingDcompWetInkHandoff = null;
            transaction.Cancel();
        }

        internal bool BeginDirectCompositionSelectionPreview(
            BitmapSource baseBitmap,
            WpfRect baseBounds,
            BitmapSource selectedBitmap,
            WpfRect selectedBounds,
            Matrix selectionTransform,
            double dpiX,
            double dpiY)
        {
            if (!UsingDirectComposition || selectedBitmap == null)
                return false;
            try
            {
                ReleaseDirectCompositionSelectionResources();
                byte[] basePixels = CopyBitmapPixels(baseBitmap);
                byte[] selectedPixels = CopyBitmapPixels(selectedBitmap);
                if (baseBitmap != null && basePixels != null
                    && baseBounds.Width > 0 && baseBounds.Height > 0)
                {
                    _dcompSelectionBaseTexture = CreateSelectionTexture(
                        basePixels,
                        baseBitmap.PixelWidth,
                        baseBitmap.PixelHeight,
                        out _dcompSelectionBaseSrv);
                    _dcompSelectionBaseBounds = baseBounds;
                    _dcompSelectionBasePixelWidth = baseBitmap.PixelWidth;
                    _dcompSelectionBasePixelHeight = baseBitmap.PixelHeight;
                }
                _dcompSelectionSelectedTexture = CreateSelectionTexture(
                    selectedPixels,
                    selectedBitmap.PixelWidth,
                    selectedBitmap.PixelHeight,
                    out _dcompSelectionSelectedSrv);
                _dcompSelectionSelectedBounds = selectedBounds;
                _dcompSelectionSelectedPixelWidth = selectedBitmap.PixelWidth;
                _dcompSelectionSelectedPixelHeight = selectedBitmap.PixelHeight;
                _dcompSelectionPreviewActive = true;
                _restoreDcompSelectionAfterNextPresent = false;
                if (RenderDirectCompositionSelectionPreview(
                        selectionTransform, dpiX, dpiY))
                    return true;
                ReleaseDirectCompositionSelectionResources();
                return false;
            }
            catch (Exception ex)
            {
                ReleaseDirectCompositionSelectionResources();
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 创建 DComp 选区预览纹理失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                return false;
            }
        }

        /// <summary>
        /// Renders the unselected base layer and selected layer directly into GPU textures
        /// on the active D3D11 device without staging readback or scene-cache invalidation.
        /// </summary>
        internal bool BeginDirectCompositionSelectionPreviewFromItems(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> baseItems,
            WpfRect baseBounds,
            int basePixelWidth,
            int basePixelHeight,
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> selectedItems,
            WpfRect selectedBounds,
            int selectedPixelWidth,
            int selectedPixelHeight,
            Matrix selectionTransform,
            double dpiX,
            double dpiY)
        {
            if (!UsingDirectComposition || !CanRender
                || selectedItems == null || selectedItems.Count == 0
                || selectedBounds.IsEmpty || selectedBounds.Width <= 0 || selectedBounds.Height <= 0
                || selectedPixelWidth <= 0 || selectedPixelHeight <= 0)
                return false;
            if (IsDeviceLost())
            {
                HandleDeviceFailure();
                return false;
            }
            if (!CanRender)
                return false;

            ID3D11Texture2D baseTex = null;
            ID3D11ShaderResourceView baseSrv = null;
            ID3D11Texture2D selTex = null;
            ID3D11ShaderResourceView selSrv = null;
            try
            {
                ReleaseDirectCompositionSelectionResources();
                if (baseItems != null && baseItems.Count > 0
                    && !baseBounds.IsEmpty && baseBounds.Width > 0 && baseBounds.Height > 0
                    && basePixelWidth > 0 && basePixelHeight > 0)
                {
                    if (!RenderItemsToGpuTexture(
                            baseItems, baseBounds, basePixelWidth, basePixelHeight,
                            out baseTex, out baseSrv))
                        return false;
                }
                if (!RenderItemsToGpuTexture(
                        selectedItems, selectedBounds, selectedPixelWidth, selectedPixelHeight,
                        out selTex, out selSrv))
                {
                    baseSrv?.Dispose();
                    baseTex?.Dispose();
                    return false;
                }

                _dcompSelectionBaseTexture = baseTex;
                _dcompSelectionBaseSrv = baseSrv;
                _dcompSelectionBaseBounds = baseTex != null ? baseBounds : WpfRect.Empty;
                _dcompSelectionBasePixelWidth = baseTex != null ? basePixelWidth : 0;
                _dcompSelectionBasePixelHeight = baseTex != null ? basePixelHeight : 0;
                _dcompSelectionSelectedTexture = selTex;
                _dcompSelectionSelectedSrv = selSrv;
                _dcompSelectionSelectedBounds = selectedBounds;
                _dcompSelectionSelectedPixelWidth = selectedPixelWidth;
                _dcompSelectionSelectedPixelHeight = selectedPixelHeight;
                baseTex = null;
                baseSrv = null;
                selTex = null;
                selSrv = null;
                _dcompSelectionPreviewActive = true;
                _restoreDcompSelectionAfterNextPresent = false;
                if (RenderDirectCompositionSelectionPreview(selectionTransform, dpiX, dpiY))
                    return true;
                ReleaseDirectCompositionSelectionResources();
                return false;
            }
            catch (Exception ex)
            {
                baseSrv?.Dispose();
                baseTex?.Dispose();
                selSrv?.Dispose();
                selTex?.Dispose();
                ReleaseDirectCompositionSelectionResources();
                LogHelper.WriteLogToFile(
                    $"[GpuInk] GPU 直绘 DComp 选区预览纹理失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                return false;
            }
        }

        private bool RenderItemsToGpuTexture(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            WpfRect worldBounds,
            int pixelWidth,
            int pixelHeight,
            out ID3D11Texture2D texture,
            out ID3D11ShaderResourceView srv)
        {
            texture = null;
            srv = null;
            pixelWidth = Math.Clamp(pixelWidth, 1, MaxTextureDimension);
            pixelHeight = Math.Clamp(pixelHeight, 1, MaxTextureDimension);
            float scaleX = pixelWidth / (float)worldBounds.Width;
            float scaleY = pixelHeight / (float)worldBounds.Height;
            float offsetX = (float)(-worldBounds.Left * scaleX);
            float offsetY = (float)(-worldBounds.Top * scaleY);

            ID3D11Texture2D offscreenTex = null;
            ID3D11RenderTargetView offscreenRtv = null;
            ID3D11ShaderResourceView offscreenSrv = null;
            ID3D11Texture2D offscreenCovTex = null;
            ID3D11RenderTargetView offscreenCovRtv = null;
            ID3D11ShaderResourceView offscreenCovSrv = null;
            var savedDevice = _device;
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
                var viewTransform = new Vector4(scaleX, scaleY, offsetX, offsetY);
                var fullClip = new RawRect(0, 0, pixelWidth, pixelHeight);
                bool d2dDirty = false;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    DrawSingleStroke(
                        item.Entry, item.Stroke, viewTransform, Vector4.Zero, fullClip,
                        offscreenRtv, offscreenTex, pixelWidth, pixelHeight, ref d2dDirty);
                }
                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                _context.PSSetShaderResource(1, null);
                offscreenSrv = _device.CreateShaderResourceView(offscreenTex);
                texture = offscreenTex;
                srv = offscreenSrv;
                offscreenTex = null;
                offscreenSrv = null;
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                try
                {
                    _context?.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context?.VSSetShaderResource(0, _pointSrv);
                    _context?.VSSetShaderResource(2, null);
                    _context?.PSSetShaderResource(1, null);
                }
                catch { }
                if (ReferenceEquals(_device, savedDevice))
                {
                    if (!ReferenceEquals(_d2dL2Target, savedD2d))
                        _d2dL2Target?.Dispose();
                    _d2dL2Target = savedD2d;
                    _coverageTexture = savedCovTex;
                    _coverageRtv = savedCovRtv;
                    _coverageSrv = savedCovSrv;
                }
                offscreenCovSrv?.Dispose();
                offscreenCovRtv?.Dispose();
                offscreenCovTex?.Dispose();
                offscreenRtv?.Dispose();
                offscreenSrv?.Dispose();
                offscreenTex?.Dispose();
            }
        }

        internal bool UpdateDirectCompositionSelectionPreview(
            Matrix selectionTransform,
            double dpiX,
            double dpiY)
        {
            return UsingDirectComposition
                && _dcompSelectionPreviewActive
                && RenderDirectCompositionSelectionPreview(
                    selectionTransform, dpiX, dpiY);
        }

        internal void EndDirectCompositionSelectionPreview()
        {
            bool hadPreview = _dcompSelectionPreviewActive;
            ReleaseDirectCompositionSelectionResources();
            _restoreDcompSelectionAfterNextPresent = false;
            if (!hadPreview || !UsingDirectComposition || !CanRender)
                return;

            var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            _presentNeedsFullBlit = true;
            PresentRegion(fullRect);
        }

        private void InvalidateDirectCompositionLiveAccumulation()
        {
            _dcompLiveAccumValid = false;
            _dcompLiveBackBufferDirtyValid = false;
            _dcompLiveBackBufferDirtyPx = default;
            _dcompLiveDrawnPointCounts.Clear();
        }

        internal bool RenderDirectCompositionLiveStrokes(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            double dpiX,
            double dpiY)
        {
            if (items == null || items.Count == 0)
            {
                ClearDirectCompositionLiveOverlay();
                return true;
            }
            var wrapped = new GpuLiveStrokeRenderItem[items.Count];
            for (int i = 0; i < items.Count; i++)
            {
                var item = items[i];
                wrapped[i] = new GpuLiveStrokeRenderItem(
                    item.Stroke,
                    item.Entry,
                    fullRebuild: true,
                    replacedSyntheticTail: false,
                    deltaDipBounds: item.Entry?.DipBounds ?? WpfRect.Empty);
            }
            return RenderDirectCompositionLiveStrokes(wrapped, dpiX, dpiY);
        }

        internal bool RenderDirectCompositionLiveStrokes(
            IReadOnlyList<GpuLiveStrokeRenderItem> items,
            double dpiX,
            double dpiY)
        {
            if (!UsingDirectComposition || !CanRender)
                return false;
            if (items == null || items.Count == 0)
            {
                ClearDirectCompositionLiveOverlay();
                return true;
            }
            bool allOpaque = true;
            for (int i = 0; i < items.Count; i++)
            {
                GpuStrokeCacheEntry entry = items[i].Entry;
                if (entry == null || entry.IsEmpty
                    || entry.Kind == GpuStrokeKind.D2DFallback)
                    return false;
                if (entry.IsErase || entry.EffectiveOpacity < 0.999f)
                    allOpaque = false;
            }
            if (IsDeviceLost())
            {
                HandleDeviceFailure();
                return false;
            }
            if (!CanRender)
                return false;

            RawRect newBounds = ComputeLiveStrokeBoundsPx(items, dpiX, dpiY);
            if (newBounds.Right <= newBounds.Left || newBounds.Bottom <= newBounds.Top)
            {
                ClearDirectCompositionLiveOverlay();
                return true;
            }
            ID3D11Texture2D backBuffer = ActivePresentationBackBuffer;
            ID3D11RenderTargetView backBufferRtv = EnsureDirectCompositionBackBufferRtv();
            if (backBuffer == null || backBufferRtv == null)
                return false;

            var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            bool full = _presentNeedsFullBlit || (_dcompPresenter?.NeedsFullPresent == true);

            bool canIncremental = !full
                && allOpaque
                && _dcompLiveAccumValid
                && _liveCompositeTexture != null
                && _liveCompositeRtv != null;
            if (canIncremental)
            {
                int matchedExisting = 0;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    if (_dcompLiveDrawnPointCounts.TryGetValue(item.Stroke, out int prevCount))
                    {
                        matchedExisting++;
                        if (item.FullRebuild || item.Entry.PointCount < prevCount)
                        {
                            canIncremental = false;
                            break;
                        }
                    }
                }
                if (matchedExisting != _dcompLiveDrawnPointCounts.Count)
                    canIncremental = false;
            }

            try
            {
                var viewTransform = new Vector4(
                    (float)(dpiX > 0 ? dpiX : 1.0),
                    (float)(dpiY > 0 ? dpiY : 1.0),
                    0f,
                    0f);

                if (canIncremental)
                {
                    BindBasePipelineState(_pixelWidth, _pixelHeight);
                    bool d2dDirty = false;
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        int curCount = item.Entry.PointCount;
                        _dcompLiveDrawnPointCounts.TryGetValue(item.Stroke, out int prevCount);
                        if (prevCount >= curCount && !item.ReplacedSyntheticTail)
                            continue;

                        int startIdx = (prevCount <= 0 || item.ReplacedSyntheticTail)
                            ? 0
                            : Math.Max(0, prevCount - 1);
                        int drawCount = curCount - startIdx;
                        if (drawCount < 2)
                            continue;

                        WpfRect segDipBounds = prevCount <= 0 || item.DeltaDipBounds.IsEmpty
                            ? item.Entry.DipBounds
                            : item.DeltaDipBounds;
                        RawRect segClipPx = IntersectRect(
                            DipRectToPx(segDipBounds, dpiX, dpiY),
                            fullRect);
                        if (segClipPx.Right <= segClipPx.Left || segClipPx.Bottom <= segClipPx.Top)
                        {
                            _dcompLiveDrawnPointCounts[item.Stroke] = curCount;
                            continue;
                        }

                        RawRect drawn = DrawSingleStroke(
                            item.Entry,
                            item.Stroke,
                            viewTransform,
                            Vector4.Zero,
                            segClipPx,
                            _liveCompositeRtv,
                            _liveCompositeTexture,
                            _pixelWidth,
                            _pixelHeight,
                            ref d2dDirty,
                            pointStartIndex: startIdx,
                            pointCount: drawCount,
                            overrideBounds: segDipBounds);
                        if (drawn.Right > drawn.Left && drawn.Bottom > drawn.Top)
                        {
                            _dcompLiveBackBufferDirtyPx = _dcompLiveBackBufferDirtyValid
                                ? UnionRect(_dcompLiveBackBufferDirtyPx, drawn)
                                : drawn;
                            _dcompLiveBackBufferDirtyValid = true;
                        }
                        _dcompLiveDrawnPointCounts[item.Stroke] = curCount;
                    }

                    _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    if (!_dcompLiveBackBufferDirtyValid)
                    {
                        _dcompLiveLastBoundsPx = _dcompLiveLastBoundsValid
                            ? UnionRect(_dcompLiveLastBoundsPx, newBounds)
                            : newBounds;
                        _dcompLiveLastBoundsValid = true;
                        return true;
                    }

                    RawRect copyDirtyPx = IntersectRect(_dcompLiveBackBufferDirtyPx, fullRect);
                    if (copyDirtyPx.Right <= copyDirtyPx.Left || copyDirtyPx.Bottom <= copyDirtyPx.Top)
                    {
                        _dcompLiveBackBufferDirtyValid = false;
                        _dcompLiveBackBufferDirtyPx = default;
                        return true;
                    }

                    var incBox = new Box(
                        copyDirtyPx.Left,
                        copyDirtyPx.Top,
                        0,
                        copyDirtyPx.Right,
                        copyDirtyPx.Bottom,
                        1);
                    _context.CopySubresourceRegion(
                        backBuffer,
                        0,
                        (uint)copyDirtyPx.Left,
                        (uint)copyDirtyPx.Top,
                        0,
                        _liveCompositeTexture,
                        0,
                        incBox);

                    if (!PresentWindowFrame(
                            null,
                            copyDirtyPx,
                            false,
                            null,
                            false,
                            1.0,
                            1.0,
                            sourceAlreadyInBackBuffer: true,
                            allowPresentSkip: true))
                    {
                        FallbackFromDirectComposition(
                            ActivePresentationFailure ?? "live Present1 failed");
                        return false;
                    }

                    if (_dcompPresenter?.LastPresentWasSkipped != true)
                    {
                        _dcompLiveBackBufferDirtyValid = false;
                        _dcompLiveBackBufferDirtyPx = default;
                    }
                    _dcompLiveLastBoundsPx = _dcompLiveLastBoundsValid
                        ? UnionRect(_dcompLiveLastBoundsPx, newBounds)
                        : newBounds;
                    _dcompLiveLastBoundsValid = true;
                    return true;
                }

                RawRect dirtyPx = _dcompLiveLastBoundsValid
                    ? UnionRect(_dcompLiveLastBoundsPx, newBounds)
                    : newBounds;
                if (full)
                    dirtyPx = fullRect;
                dirtyPx = IntersectRect(dirtyPx, fullRect);
                if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top)
                    return true;

                if (allOpaque)
                {
                    EnsureLiveCompositeSurface();
                }

                if (allOpaque && _liveCompositeTexture != null && _liveCompositeRtv != null)
                {
                    _context.CopyResource(_liveCompositeTexture, _l2WorkTexture);
                    BindBasePipelineState(_pixelWidth, _pixelHeight);
                    bool d2dDirty = false;
                    _dcompLiveDrawnPointCounts.Clear();
                    for (int i = 0; i < items.Count; i++)
                    {
                        var item = items[i];
                        DrawSingleStroke(
                            item.Entry,
                            item.Stroke,
                            viewTransform,
                            Vector4.Zero,
                            dirtyPx,
                            _liveCompositeRtv,
                            _liveCompositeTexture,
                            _pixelWidth,
                            _pixelHeight,
                            ref d2dDirty);
                        _dcompLiveDrawnPointCounts[item.Stroke] = item.Entry.PointCount;
                    }

                    _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    var box = new Box(
                        dirtyPx.Left,
                        dirtyPx.Top,
                        0,
                        dirtyPx.Right,
                        dirtyPx.Bottom,
                        1);
                    _context.CopySubresourceRegion(
                        backBuffer,
                        0,
                        (uint)dirtyPx.Left,
                        (uint)dirtyPx.Top,
                        0,
                        _liveCompositeTexture,
                        0,
                        box);

                    if (!PresentWindowFrame(
                            null,
                            dirtyPx,
                            full,
                            null,
                            false,
                            1.0,
                            1.0,
                            sourceAlreadyInBackBuffer: true,
                            allowPresentSkip: !full))
                    {
                        FallbackFromDirectComposition(
                            ActivePresentationFailure ?? "live Present1 failed");
                        return false;
                    }

                    bool skipped = _dcompPresenter?.LastPresentWasSkipped == true;
                    if (!skipped)
                        _presentNeedsFullBlit = false;
                    _dcompLiveAccumValid = true;
                    if (skipped)
                    {
                        _dcompLiveBackBufferDirtyPx = _dcompLiveBackBufferDirtyValid
                            ? UnionRect(_dcompLiveBackBufferDirtyPx, dirtyPx)
                            : dirtyPx;
                        _dcompLiveBackBufferDirtyValid = true;
                    }
                    else
                    {
                        _dcompLiveBackBufferDirtyValid = false;
                        _dcompLiveBackBufferDirtyPx = default;
                    }
                    _dcompLiveLastBoundsPx = skipped ? dirtyPx : newBounds;
                    _dcompLiveLastBoundsValid = true;
                    return true;
                }

                InvalidateDirectCompositionLiveAccumulation();
                var fallbackBox = new Box(
                    dirtyPx.Left,
                    dirtyPx.Top,
                    0,
                    dirtyPx.Right,
                    dirtyPx.Bottom,
                    1);
                _context.CopySubresourceRegion(
                    backBuffer,
                    0,
                    (uint)dirtyPx.Left,
                    (uint)dirtyPx.Top,
                    0,
                    _l2WorkTexture,
                    0,
                    fallbackBox);

                BindBasePipelineState(_pixelWidth, _pixelHeight);
                bool d2dDirtyFallback = false;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    DrawSingleStroke(
                        item.Entry,
                        item.Stroke,
                        viewTransform,
                        Vector4.Zero,
                        dirtyPx,
                        backBufferRtv,
                        backBuffer,
                        _pixelWidth,
                        _pixelHeight,
                        ref d2dDirtyFallback);
                }

                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                if (!PresentWindowFrame(
                        null,
                        dirtyPx,
                        full,
                        null,
                        false,
                        1.0,
                        1.0,
                        sourceAlreadyInBackBuffer: true,
                        allowPresentSkip: !full))
                {
                    FallbackFromDirectComposition(
                        ActivePresentationFailure ?? "live Present1 failed");
                    return false;
                }

                bool fallbackSkipped = _dcompPresenter?.LastPresentWasSkipped == true;
                if (!fallbackSkipped)
                    _presentNeedsFullBlit = false;
                // 若 Present1(DoNotWait) 因 WasStillDrawing 跳帧，交换链未翻转：前台仍保留上一帧的
                // 旧覆盖区、后台又写入了本帧的新覆盖区，必须保留两者并集 dirtyPx 作为下帧恢复脏区，
                // 避免切换工具或擦除收尾时在 FlipSequential 表面残留脏像素。
                _dcompLiveLastBoundsPx = fallbackSkipped
                    ? dirtyPx
                    : newBounds;
                _dcompLiveLastBoundsValid = true;
                return true;
            }
            catch (Exception ex)
            {
                InvalidateDirectCompositionLiveAccumulation();
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DComp 湿墨迹合成失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                FallbackFromDirectComposition(ex.Message);
                return false;
            }
        }

        internal void ClearDirectCompositionLiveOverlay(bool presentRestore = true)
        {
            InvalidateDirectCompositionLiveAccumulation();
            if (!_dcompLiveLastBoundsValid)
                return;
            if (!presentRestore)
                return;
            RawRect dirtyPx = _dcompLiveLastBoundsPx;
            _dcompLiveLastBoundsPx = default;
            _dcompLiveLastBoundsValid = false;
            if (!UsingDirectComposition || !CanRender
                || ActivePresentationBackBuffer == null)
                return;

            var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            bool full = _presentNeedsFullBlit;
            dirtyPx = full ? fullRect : IntersectRect(dirtyPx, fullRect);
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top)
                return;

            try
            {
                var box = new Box(
                    dirtyPx.Left,
                    dirtyPx.Top,
                    0,
                    dirtyPx.Right,
                    dirtyPx.Bottom,
                    1);
                _context.CopySubresourceRegion(
                    ActivePresentationBackBuffer,
                    0,
                    (uint)dirtyPx.Left,
                    (uint)dirtyPx.Top,
                    0,
                    _l2WorkTexture,
                    0,
                    box);
                if (PresentWindowFrame(
                        null,
                        dirtyPx,
                        full,
                        null,
                        false,
                        1.0,
                        1.0,
                        sourceAlreadyInBackBuffer: true))
                {
                    _presentNeedsFullBlit = false;
                }
                else
                {
                    FallbackFromDirectComposition(
                        ActivePresentationFailure ?? "live clear Present1 failed");
                }
            }
            catch (Exception ex)
            {
                FallbackFromDirectComposition(ex.Message);
            }
        }

        internal bool RenderLiveOverlayStrokes(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            double dpiX,
            double dpiY)
        {
            if (UsingDirectComposition)
                return RenderDirectCompositionLiveStrokes(items, dpiX, dpiY);
            if (!CanRender)
                return false;
            if (items == null || items.Count == 0)
            {
                ClearLiveOverlay(presentRestore: true);
                return true;
            }
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Entry == null || items[i].Entry.IsEmpty
                    || items[i].Entry.Kind == GpuStrokeKind.D2DFallback)
                    return false;
            }
            if (IsDeviceLost())
            {
                HandleDeviceFailure();
                return false;
            }
            if (!CanRender)
                return false;

            RawRect newBounds = ComputeLiveStrokeBoundsPx(items, dpiX, dpiY);
            if (newBounds.Right <= newBounds.Left || newBounds.Bottom <= newBounds.Top)
            {
                ClearLiveOverlay(presentRestore: true);
                return true;
            }

            var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            RawRect dirtyPx = _nonDcompLiveLastBoundsValid
                ? UnionRect(_nonDcompLiveLastBoundsPx, newBounds)
                : newBounds;
            if (_presentNeedsFullBlit)
                dirtyPx = fullRect;
            dirtyPx = IntersectRect(dirtyPx, fullRect);
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top)
                return true;

            try
            {
                InvalidateDirectCompositionLiveAccumulation();
                EnsureLiveCompositeSurface();
                if (_liveCompositeTexture == null || _liveCompositeRtv == null)
                    return false;

                if (UsingNativeHwndPresentation)
                {
                    // HWND 呈现器每帧合成整张背景/墨迹表面，不能只初始化脏区，
                    // 否则未触碰区域会读到刚创建的未定义纹理。
                    _context.CopyResource(_liveCompositeTexture, _l2WorkTexture);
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
                        _liveCompositeTexture,
                        0,
                        (uint)dirtyPx.Left,
                        (uint)dirtyPx.Top,
                        0,
                        _l2WorkTexture,
                        0,
                        box);
                }

                BindBasePipelineState(_pixelWidth, _pixelHeight);
                var viewTransform = new Vector4(
                    (float)(dpiX > 0 ? dpiX : 1.0),
                    (float)(dpiY > 0 ? dpiY : 1.0),
                    0f,
                    0f);
                bool d2dDirty = false;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    DrawSingleStroke(
                        item.Entry,
                        item.Stroke,
                        viewTransform,
                        Vector4.Zero,
                        dirtyPx,
                        _liveCompositeRtv,
                        _liveCompositeTexture,
                        _pixelWidth,
                        _pixelHeight,
                        ref d2dDirty);
                }

                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                PresentSourceTextureRegion(_liveCompositeTexture, dirtyPx);
                _nonDcompLiveLastBoundsPx = newBounds;
                _nonDcompLiveLastBoundsValid = true;
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] 实时叠加层合成失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                return false;
            }
        }

        internal void ClearLiveOverlay(bool presentRestore = true)
        {
            if (UsingDirectComposition)
            {
                ClearDirectCompositionLiveOverlay(presentRestore);
                return;
            }
            if (!_nonDcompLiveLastBoundsValid || !presentRestore)
                return;
            RawRect dirtyPx = _nonDcompLiveLastBoundsPx;
            _nonDcompLiveLastBoundsValid = false;
            _nonDcompLiveLastBoundsPx = default;
            if (!CanRender)
                return;
            PresentRegion(dirtyPx);
        }

        private void EnsureLiveCompositeSurface()
        {
            if (_liveCompositeTexture != null
                && _liveCompositeTexture.Description.Width == (uint)_pixelWidth
                && _liveCompositeTexture.Description.Height == (uint)_pixelHeight)
                return;
            _liveCompositeRtv?.Dispose();
            _liveCompositeRtv = null;
            _liveCompositeTexture?.Dispose();
            _liveCompositeTexture = null;
            if (_device == null || _pixelWidth <= 0 || _pixelHeight <= 0)
                return;
            _liveCompositeTexture = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)_pixelWidth,
                Height = (uint)_pixelHeight,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Default,
                BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
            });
            _liveCompositeRtv = _device.CreateRenderTargetView(_liveCompositeTexture);
        }

        private ID3D11Texture2D ActivePresentationBackBuffer =>
            UsingDirectComposition
                ? _dcompPresenter?.BackBuffer
                : UsingNativeHwndPresentation
                    ? _hwndPresenter?.BackBuffer
                    : null;

        private bool PresentWindowFrame(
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
            if (UsingDirectComposition)
            {
                return _dcompPresenter?.Present(
                    source,
                    dirtyPx,
                    forceFullFrame,
                    transformAfterPresent,
                    restoreSelectionAfterPresent,
                    dpiX,
                    dpiY,
                    sourceAlreadyInBackBuffer,
                    forceAtomicHandoff,
                    allowPresentSkip,
                    handoff) == true;
            }
            if (UsingNativeHwndPresentation && !sourceAlreadyInBackBuffer)
            {
                return _hwndPresenter?.Present(
                    source ?? _l2WorkTexture,
                    dirtyPx,
                    forceFullFrame) == true;
            }
            return false;
        }

        private string ActivePresentationFailure =>
            UsingDirectComposition
                ? _dcompPresenter?.LastFailure
                : _hwndPresenter?.LastFailure;

        private ID3D11RenderTargetView EnsureDirectCompositionBackBufferRtv()
        {
            if (!UsingDirectComposition || _dcompPresenter?.BackBuffer == null)
                return null;
            long generation = _dcompPresenter.SurfaceGeneration;
            if (_dcompBackBufferRtv == null || _dcompBackBufferRtvGeneration != generation)
            {
                _dcompBackBufferRtv?.Dispose();
                _dcompBackBufferRtv = _device.CreateRenderTargetView(_dcompPresenter.BackBuffer);
                _dcompBackBufferRtvGeneration = generation;
            }
            return _dcompBackBufferRtv;
        }

        private void ReleaseStaleDirectCompositionBackBufferView()
        {
            if (_dcompBackBufferRtv == null || _dcompPresenter == null
                || _dcompBackBufferRtvGeneration == _dcompPresenter.SurfaceGeneration)
                return;
            _dcompBackBufferRtv.Dispose();
            _dcompBackBufferRtv = null;
            _dcompBackBufferRtvGeneration = -1;
        }

        private static RawRect ComputeLiveStrokeBoundsPx(
            IReadOnlyList<GpuLiveStrokeRenderItem> items,
            double dpiX,
            double dpiY)
        {
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            dpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            dpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            for (int i = 0; i < items.Count; i++)
            {
                WpfRect b = items[i].Entry.DipBounds;
                if (b.IsEmpty) continue;
                minX = Math.Min(minX, b.Left * dpiX);
                minY = Math.Min(minY, b.Top * dpiY);
                maxX = Math.Max(maxX, b.Right * dpiX);
                maxY = Math.Max(maxY, b.Bottom * dpiY);
            }
            if (!double.IsFinite(minX) || !double.IsFinite(minY)
                || !double.IsFinite(maxX) || !double.IsFinite(maxY))
                return default;
            return new RawRect(
                ClampDoubleToInt(Math.Floor(minX) - 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Floor(minY) - 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Ceiling(maxX) + 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Ceiling(maxY) + 4.0, -1_000_000, 1_000_000));
        }

        private static RawRect DipRectToPx(WpfRect dipRect, double dpiX, double dpiY)
        {
            if (dipRect.IsEmpty)
                return default;
            dpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            dpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            double minX = dipRect.Left * dpiX;
            double minY = dipRect.Top * dpiY;
            double maxX = dipRect.Right * dpiX;
            double maxY = dipRect.Bottom * dpiY;
            if (!double.IsFinite(minX) || !double.IsFinite(minY)
                || !double.IsFinite(maxX) || !double.IsFinite(maxY))
                return default;
            return new RawRect(
                ClampDoubleToInt(Math.Floor(minX) - 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Floor(minY) - 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Ceiling(maxX) + 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Ceiling(maxY) + 4.0, -1_000_000, 1_000_000));
        }

        private static RawRect ComputeLiveStrokeBoundsPx(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            double dpiX,
            double dpiY)
        {
            double minX = double.PositiveInfinity;
            double minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity;
            double maxY = double.NegativeInfinity;
            dpiX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            dpiY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            for (int i = 0; i < items.Count; i++)
            {
                WpfRect b = items[i].Entry.DipBounds;
                if (b.IsEmpty) continue;
                minX = Math.Min(minX, b.Left * dpiX);
                minY = Math.Min(minY, b.Top * dpiY);
                maxX = Math.Max(maxX, b.Right * dpiX);
                maxY = Math.Max(maxY, b.Bottom * dpiY);
            }
            if (!double.IsFinite(minX) || !double.IsFinite(minY)
                || !double.IsFinite(maxX) || !double.IsFinite(maxY))
                return default;
            return new RawRect(
                ClampDoubleToInt(Math.Floor(minX) - 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Floor(minY) - 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Ceiling(maxX) + 4.0, -1_000_000, 1_000_000),
                ClampDoubleToInt(Math.Ceiling(maxY) + 4.0, -1_000_000, 1_000_000));
        }

        private static int ClampDoubleToInt(double value, int min, int max)
        {
            if (double.IsNaN(value)) return min;
            if (value <= min) return min;
            if (value >= max) return max;
            return (int)value;
        }

        private static byte[] CopyBitmapPixels(BitmapSource source)
        {
            if (source == null)
                return null;
            BitmapSource pbgra = source.Format == PixelFormats.Pbgra32
                ? source
                : new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
            int stride = pbgra.PixelWidth * 4;
            byte[] pixels = new byte[stride * pbgra.PixelHeight];
            pbgra.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        private static bool TryCreateDevice(DriverType driverType, out ID3D11Device device, out ID3D11DeviceContext context)
        {
            device = null;
            context = null;
            FeatureLevel[] requestedLevels =
                FeatureLevelsOverride ?? SupportedFeatureLevels;
            Result hr = D3D11.D3D11CreateDevice(
                null,
                driverType,
                DeviceCreationFlags.BgraSupport,
                requestedLevels,
                out device,
                out _,
                out context);
            if (hr.Failure
                && FeatureLevelsOverride == null
                && requestedLevels.Length > 1
                && requestedLevels[0] == FeatureLevel.Level_11_1)
            {
                // Windows 7 returns E_INVALIDARG when 11_1 is present in the list.
                var win7Levels = new FeatureLevel[requestedLevels.Length - 1];
                Array.Copy(requestedLevels, 1, win7Levels, 0, win7Levels.Length);
                hr = D3D11.D3D11CreateDevice(
                    null,
                    driverType,
                    DeviceCreationFlags.BgraSupport,
                    win7Levels,
                    out device,
                    out _,
                    out context);
            }
            if (hr.Success && device != null && context != null)
            {
                try
                {
                    using IDXGIDevice1 dxgiDevice = device.QueryInterface<IDXGIDevice1>();
                    dxgiDevice.MaximumFrameLatency = 1;
                }
                catch
                {
                    // Device-wide latency is a backpressure hint; older drivers can reject it.
                }
                return true;
            }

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
                bool reuseDcompPresenter = _preferDComp && _isHardware
                    && _dcompPresenter != null;
                bool reuseHwndPresenter = _preferHwndPresentation
                    && _hwndPresenter != null;
                ReleaseSizeDependentResources(
                    keepDCompPresenter: reuseDcompPresenter,
                    keepHwndPresenter: reuseHwndPresenter);
                _batchedPathVerified = false;
                _singleStrokePathVerified = false;
                _pixelWidth = pixelWidth;
                _pixelHeight = pixelHeight;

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
                _l2WorkSrv = _device.CreateShaderResourceView(_l2WorkTexture);
                _context.ClearRenderTargetView(_l2WorkRtv, new Color4(0f, 0f, 0f, 0f));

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
                _usingDComp = false;
                _usingHwndPresentation = false;
                if (_preferDComp && _isHardware)
                {
                    bool presenterReady = (reuseDcompPresenter || TryCreateDCompPresenter())
                        && _dcompPresenter != null
                        && _dcompPresenter.EnsureSize(pixelWidth, pixelHeight);
                    if (presenterReady)
                    {
                        _usingDComp = true;
                        if (_hasNativeBackground)
                        {
                            if (_nativeBackgroundUsesBitmap)
                            {
                                _dcompPresenter.SetBackgroundBitmap(
                                    _nativeBackgroundBitmapPixels,
                                    _nativeBackgroundBitmapWidth,
                                    _nativeBackgroundBitmapHeight);
                            }
                            else
                            {
                                _dcompPresenter.SetBackground(
                                    _nativeBackgroundColor,
                                    _nativeBackgroundPattern,
                                    _nativeBackgroundDpiX,
                                    _nativeBackgroundDpiY);
                            }
                        }
                        _pendingDcompTransformAfterPresent = null;
                        if (!reuseDcompPresenter)
                            PrewarmDirectCompositionTexturePreviewPipeline();
                    }
                    else
                    {
                        _preferDComp = false;
                        _dcompPresenter?.Dispose();
                        _dcompPresenter = null;
                        _usingDComp = false;
                        LogHelper.WriteLogToFile(
                            "[GpuInk] DirectComposition 交换链创建失败，当前设备改用 D3DImage/WriteableBitmap",
                            LogHelper.LogType.Warning);
                    }
                }

                if (!_usingDComp && _preferHwndPresentation
                    && _hwndOwnerHwnd != IntPtr.Zero)
                {
                    bool presenterReady =
                        (reuseHwndPresenter
                         || _hwndPresenter != null
                         || TryEnableHwndPresentation(_hwndOwnerHwnd))
                        && _hwndPresenter != null
                        && _hwndPresenter.EnsureSize(pixelWidth, pixelHeight);
                    if (presenterReady)
                    {
                        _usingHwndPresentation = true;
                    }
                    else
                    {
                        _preferHwndPresentation = false;
                        _hwndPresenter?.Dispose();
                        _hwndPresenter = null;
                        _usingHwndPresentation = false;
                        LogHelper.WriteLogToFile(
                            "[GpuInk] HWND D3D11 交换链创建失败，当前设备改用 D3DImage/WriteableBitmap",
                            LogHelper.LogType.Warning);
                    }
                }

                if (!_usingDComp && !_usingHwndPresentation)
                    EnsureD3D9BridgeIfNeeded();
                bool tryShared = !_usingDComp && !_usingHwndPresentation
                    && _isHardware && !PreferWriteableBitmapPresent
                    && !_d3d9BridgeFailed && _d3d9Bridge != null && _d3d9Bridge.IsAvailable
                    && _d3dImage != null;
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
                        _context.Flush();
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

                if (!_usingDComp && !_usingHwndPresentation && !_usingD3DImage)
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

        private void EnsureD3D9BridgeIfNeeded()
        {
            if (!_isHardware || PreferWriteableBitmapPresent || _d3d9BridgeFailed)
                return;
            if (_d3d9Bridge == null)
                _d3d9Bridge = D3D9ExSharedSurfaceBridge.TryCreate(TryGetCurrentAdapterLuid());
            if (_d3d9Bridge == null || !_d3d9Bridge.IsAvailable)
                _d3d9BridgeFailed = true;
        }

        private long? TryGetCurrentAdapterLuid()
        {
            if (_device == null) return null;
            try
            {
                using IDXGIDevice dxgiDevice = _device.QueryInterface<IDXGIDevice>();
                using IDXGIAdapter adapter = dxgiDevice.GetAdapter();
                var luid = adapter.Description.Luid;
                return ((long)luid.HighPart << 32) | (uint)luid.LowPart;
            }
            catch
            {
                return null;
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
                    {
                        _context.CopyResource(_l2PresentTexture, _l2WorkTexture);
                        WaitForGpuCompletionBounded();
                    }
                    _d3dImage.SetBackBuffer(D3DResourceType.IDirect3DSurface9, surfacePtr, enableSoftwareFallback: true);
                    if (_pixelWidth > 0 && _pixelHeight > 0)
                        _d3dImage.AddDirtyRect(new Int32Rect(0, 0, _pixelWidth, _pixelHeight));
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

        private void FallbackFromDirectComposition(string reason)
        {
            _lastDirectCompositionFailure = reason ?? string.Empty;
            if (_usingDComp || _dcompPresenter != null)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DirectComposition 呈现失败，改用 WriteableBitmap：{reason}",
                    LogHelper.LogType.Warning);
                GpuInkZoomDiagnostics.Warning("dcomp-fallback",
                    $"outcome=writeable-bitmap reason={reason} size={_pixelWidth}x{_pixelHeight}");
            }
            _usingDComp = false;
            _preferDComp = false;
            _nativeCompositionLayoutActive = false;
            _pendingDcompTransformAfterPresent = null;
            _restoreDcompSelectionAfterNextPresent = false;
            ReleaseDirectCompositionSelectionResources();
            ReleaseDirectCompositionWorldPreviewTexture();
            _dcompLiveLastBoundsValid = false;
            _dcompLiveLastBoundsPx = default;
            InvalidateDirectCompositionLiveAccumulation();
            _nonDcompLiveLastBoundsValid = false;
            _nonDcompLiveLastBoundsPx = default;
            _liveCompositeRtv?.Dispose();
            _liveCompositeRtv = null;
            _liveCompositeTexture?.Dispose();
            _liveCompositeTexture = null;
            _dcompBackBufferRtv?.Dispose();
            _dcompBackBufferRtv = null;
            _dcompBackBufferRtvGeneration = -1;
            _dcompPresenter?.Dispose();
            _dcompPresenter = null;
            _presentNeedsFullBlit = true;
            _usingD3DImage = false;
            if (_pixelWidth > 0 && _pixelHeight > 0)
                EnsureWriteableBitmapAndStaging(_pixelWidth, _pixelHeight);
        }

        private void FallbackFromNativeHwndPresentation(string reason)
        {
            if (_usingHwndPresentation || _hwndPresenter != null)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] HWND D3D11 呈现失败，改用 WriteableBitmap：{reason}",
                    LogHelper.LogType.Warning);
                GpuInkZoomDiagnostics.Warning("hwnd-fallback",
                    $"outcome=writeable-bitmap reason={reason} size={_pixelWidth}x{_pixelHeight}");
            }

            _usingHwndPresentation = false;
            _preferHwndPresentation = false;
            _nativeCompositionLayoutActive = false;
            _hwndPresenter?.Dispose();
            _hwndPresenter = null;
            _dcompBackBufferRtv?.Dispose();
            _dcompBackBufferRtv = null;
            _dcompBackBufferRtvGeneration = -1;
            _presentNeedsFullBlit = true;
            _usingD3DImage = false;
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

        internal void ReleaseIdleSurfaces(
            bool keepDCompPresenter = false,
            bool keepHwndPresenter = false)
        {
            if (_disposed) return;
            ReleaseSceneCache();
            ReleaseSizeDependentResources(
                keepDCompPresenter: keepDCompPresenter,
                keepHwndPresenter: keepHwndPresenter);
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

            void RecordExactRenderTiming()
            {
                if (isPreview) return;
                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                if (!double.IsFinite(elapsed) || elapsed < 0) return;
                _lastExactRenderMs = elapsed;
                _exactRenderMsEma = _exactRenderMsEma <= 0
                    ? elapsed
                    : _exactRenderMsEma * 0.65 + elapsed * 0.35;
            }

            void TraceRender(string outcome, bool? batchedOverride = null)
            {
                RecordExactRenderTiming();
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
                    $"presenting={(UsingDirectComposition ? "dcomp" : UsingNativeHwndPresentation ? "hwnd-d3d11" : _usingD3DImage ? "d3dimage" : "writeableBitmap")}";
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
            InvalidateDirectCompositionLiveAccumulation();
            _context.ClearRenderTargetView(_l2WorkRtv, new Color4(0f, 0f, 0f, 0f));
            BindBasePipelineState(_pixelWidth, _pixelHeight);

            var fullClip = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            bool d2dDirty = false;

            if (items.Count == 0)
            {
                ReleaseSceneCache();
            }
            else if (allowBatching && sceneVersion >= 0
                     && EnsureSceneCache(items, sceneVersion, includePreviewLods: false))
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
            if (!isPreview)
                _exactFullRenderGeneration++;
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
            bool nativePresentation = UsingDirectComposition || UsingNativeHwndPresentation;
            ID3D11Texture2D probeSource = nativePresentation
                ? _l2WorkTexture
                : (_usingD3DImage ? _l2PresentTexture : null);
            if ((nativePresentation || _usingD3DImage) && probeSource == null) return true;
            if (!nativePresentation && !_usingD3DImage && _writeableBitmap == null) return true;

            int patch = Math.Min(ProbePatchSize, Math.Min(_pixelWidth, _pixelHeight));
            if (patch < 8) return true;

            float det = viewTransform.X * viewTransform.Y - viewTransform2.X * viewTransform2.Y;
            float radiusScale = MathF.Sqrt(MathF.Abs(det));
            if (!(radiusScale > 0f)) return true;

            int[] px = new int[ProbePatchCount];
            int[] py = new int[ProbePatchCount];
            int count = 0;

            int lastEraseIndex = -1;
            for (int i = 0; i < items.Count; i++)
            {
                if (items[i].Entry?.IsErase == true)
                    lastEraseIndex = i;
            }

            for (int i = lastEraseIndex + 1; i < items.Count && count < ProbePatchCount; i++)
            {
                GpuStrokeCacheEntry entry = items[i].Entry;
                if (entry == null || entry.IsEmpty || entry.IsErase || entry.Kind == GpuStrokeKind.D2DFallback) continue;
                GpuInkPoint[] pts = entry.Points;
                if (pts == null || pts.Length < 2 || entry.EffectiveOpacity < 0.1f) continue;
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

            if (!nativePresentation && !_usingD3DImage)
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
                    _context.CopySubresourceRegion(_probeTexture, 0, (uint)(i * patch), 0, 0, probeSource, 0, box);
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
                    string presentPath = UsingDirectComposition
                        ? "DirectComposition"
                        : UsingNativeHwndPresentation
                            ? "HWND D3D11"
                            : "D3DImage";
                    detail = $"采样点全部透明 (maxAlpha={maxAlpha}, 采样数={count}, 笔画数={items.Count}, 呈现路径={presentPath}, 批量={!_batchingDisabled})";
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
            // LOD0 already contains every segment needed for exact rendering and DComp
            // bitmap previews. Rebuilding the whole scene just to synthesize an optional
            // preview LOD stalls the first touch frame for roughly a second on dense UInk.
            if (_cachedSceneVersion == sceneVersion && _sceneRuns != null)
                return true;

            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            ReleaseSceneCache();
            long diagBuild = ++_sceneCacheBuildCount;

            int totalPreviewPoints = 0;
            int totalPreviewSegments = 0;
            int totalExactSegments = 0;
            int maxPoints = 0;
            int totalExactPoints = 0;
            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i].Entry;
                if (entry?.Points != null && entry.Points.Length > maxPoints)
                    maxPoints = entry.Points.Length;
                if (IsBatchableOpaqueCapsule(entry))
                {
                    totalExactPoints += entry.Points.Length;
                    totalExactSegments += entry.Points.Length - 1;
                }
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

            bool buildLod = includePreviewLods && totalPreviewSegments > LodSegmentThreshold;
            if ((!buildLod && totalExactSegments == 0) || totalPreviewSegments == 0)
            {
                _sceneRuns = new List<SceneRun>(items.Count);
                for (int i = 0; i < items.Count; i++)
                    _sceneRuns.Add(new SceneRun(SceneLodCount) { IsBatched = false, StrokeIndex = i });
                _sceneExactSegmentData = Array.Empty<GpuSceneSegment>();
                ReleaseDirectCompositionSceneIndex();
                _sceneTotalSegmentsLod0 = 0;
                _sceneSourceSegments = totalPreviewSegments;
                _cachedSceneVersion = sceneVersion;
                TraceSceneBuild("no-batchable-segments");
                return true;
            }

            var allPoints = new List<GpuInkPoint>(buildLod ? totalPreviewPoints : totalExactPoints);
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
            var exactSegmentChunks = new List<DcompSceneSegmentChunk>(
                Math.Max(
                    items.Count,
                    totalExactSegments / DcompSceneChunkSegmentCount
                        + items.Count));
            var exactSegmentBounds =
                new List<Vector4>(totalExactSegments);
            // Coarse 64-segment chunks let a tile plan skip most of a dense
            // imported page without building an all-scene tile dictionary.
            long dcompIndexStarted = GpuInkZoomDiagnostics.StartTiming();

            for (int i = 0; i < items.Count; i++)
            {
                var entry = items[i].Entry;
                bool isBatchableExact = IsBatchableOpaqueCapsule(entry);
                int pointBase = -1;
                if (isBatchableExact || (buildLod && IsPreviewBatchable(entry)))
                {
                    pointBase = allPoints.Count;
                    var points = entry.Points;
                    for (int p = 0; p < points.Length; p++) allPoints.Add(points[p]);
                    if (itemPointBase != null) itemPointBase[i] = pointBase;
                }

                if (!isBatchableExact)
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
                GpuInkPoint[] batchPoints = entry.Points;
                int chunkStart = segs[0].Count;
                int chunkCount = 0;
                float chunkLeft = float.PositiveInfinity;
                float chunkTop = float.PositiveInfinity;
                float chunkRight = float.NegativeInfinity;
                float chunkBottom = float.NegativeInfinity;
                for (int p = 0; p < count - 1; p++)
                {
                    GpuInkPoint a = batchPoints[p];
                    GpuInkPoint b = batchPoints[p + 1];
                    float radius = Math.Max(
                        Math.Max(a.R1, b.R1),
                        Math.Max(a.R2, b.R2)) + 2.0f;
                    float left = Math.Min(a.X, b.X) - radius;
                    float top = Math.Min(a.Y, b.Y) - radius;
                    float right = Math.Max(a.X, b.X) + radius;
                    float bottom = Math.Max(a.Y, b.Y) + radius;
                    exactSegmentBounds.Add(
                        new Vector4(left, top, right, bottom));
                    if (left < chunkLeft) chunkLeft = left;
                    if (top < chunkTop) chunkTop = top;
                    if (right > chunkRight) chunkRight = right;
                    if (bottom > chunkBottom) chunkBottom = bottom;
                    chunkCount++;
                    segs[0].Add(new GpuSceneSegment((uint)pointBase + (uint)p,
                        (uint)pointBase + (uint)(p + 1), packedColor));
                    if (chunkCount < DcompSceneChunkSegmentCount)
                        continue;
                    exactSegmentChunks.Add(new DcompSceneSegmentChunk(
                        chunkStart,
                        chunkCount,
                        new WpfRect(
                            chunkLeft,
                            chunkTop,
                            chunkRight - chunkLeft,
                            chunkBottom - chunkTop)));
                    chunkStart = segs[0].Count;
                    chunkCount = 0;
                    chunkLeft = float.PositiveInfinity;
                    chunkTop = float.PositiveInfinity;
                    chunkRight = float.NegativeInfinity;
                    chunkBottom = float.NegativeInfinity;
                }
                if (chunkCount > 0)
                {
                    exactSegmentChunks.Add(new DcompSceneSegmentChunk(
                        chunkStart,
                        chunkCount,
                        new WpfRect(
                            chunkLeft,
                            chunkTop,
                            chunkRight - chunkLeft,
                            chunkBottom - chunkTop)));
                }
            }
            if (inExactRun)
            {
                var completed = new SceneRun(SceneLodCount) { IsBatched = true };
                completed.LodOffsets[0] = exactRunStart;
                completed.LodCounts[0] = segs[0].Count - exactRunStart;
                exactRuns.Add(completed);
            }
            _lastDcompSceneIndexMilliseconds =
                GpuInkZoomDiagnostics.ElapsedMilliseconds(dcompIndexStarted);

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
            _sceneExactSegmentData = segs[0].ToArray();
            _sceneExactSegmentChunks = exactSegmentChunks.ToArray();
            _sceneExactSegmentBounds = exactSegmentBounds.ToArray();
            BuildDirectCompositionChunkIndex();
            _sceneTotalSegmentsLod0 = totalExactSegments;
            _sceneSourceSegments = totalPreviewSegments;
            _cachedSceneVersion = sceneVersion;
            string chunkIndexDetails =
                $"segments={_sceneExactSegmentData.Length} " +
                $"chunks={_sceneExactSegmentChunks.Length} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(_lastDcompSceneIndexMilliseconds)}";
            GpuInkZoomDiagnostics.Trace(
                "engine-dcomp-chunk-index", chunkIndexDetails);
            if (_lastDcompSceneIndexMilliseconds >= 20)
                GpuInkZoomDiagnostics.Warning(
                    "dcomp-chunk-index-slow", chunkIndexDetails);
            TraceSceneBuild("ready", buildLod);
            return true;
        }

        private static bool IsBatchableOpaqueCapsule(GpuStrokeCacheEntry entry)
            => entry != null && !entry.IsEmpty && !entry.IsErase
               && entry.Kind == GpuStrokeKind.RoundCapsule && entry.EffectiveOpacity >= 0.999f;

        private static bool IsPreviewBatchable(GpuStrokeCacheEntry entry)
            => entry != null && !entry.IsEmpty && !entry.IsErase
               && entry.Kind != GpuStrokeKind.D2DFallback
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

        private void BuildDirectCompositionChunkIndex()
        {
            long started = GpuInkZoomDiagnostics.StartTiming();
            var spatialIndex = new Dictionary<(int X, int Y), List<int>>();
            var overflow = new List<int>();
            for (int chunkIndex = 0;
                 chunkIndex < _sceneExactSegmentChunks.Length;
                 chunkIndex++)
            {
                WpfRect bounds = _sceneExactSegmentChunks[chunkIndex].WorldBounds;
                double minX = Math.Floor(
                    bounds.Left / DcompSceneChunkIndexCellSize);
                double maxX = Math.Floor(
                    bounds.Right / DcompSceneChunkIndexCellSize);
                double minY = Math.Floor(
                    bounds.Top / DcompSceneChunkIndexCellSize);
                double maxY = Math.Floor(
                    bounds.Bottom / DcompSceneChunkIndexCellSize);
                if (!double.IsFinite(minX) || !double.IsFinite(maxX)
                    || !double.IsFinite(minY) || !double.IsFinite(maxY)
                    || minX < -1_000_000 || maxX > 1_000_000
                    || minY < -1_000_000 || maxY > 1_000_000
                    || maxX - minX > 4 || maxY - minY > 4)
                {
                    overflow.Add(chunkIndex);
                    continue;
                }
                int cellMinX = (int)minX;
                int cellMaxX = (int)maxX;
                int cellMinY = (int)minY;
                int cellMaxY = (int)maxY;
                long cellCount =
                    (long)(cellMaxX - cellMinX + 1) *
                    (cellMaxY - cellMinY + 1);
                if (cellCount > DcompSceneChunkIndexMaxCells)
                {
                    overflow.Add(chunkIndex);
                    continue;
                }
                for (int y = cellMinY; y <= cellMaxY; y++)
                {
                    for (int x = cellMinX; x <= cellMaxX; x++)
                    {
                        var key = (x, y);
                        if (!spatialIndex.TryGetValue(key, out List<int> list))
                        {
                            list = new List<int>();
                            spatialIndex[key] = list;
                        }
                        list.Add(chunkIndex);
                    }
                }
            }
            _sceneChunkSpatialIndex = spatialIndex;
            _sceneChunkSpatialOverflow = overflow;
            _sceneChunkSeen = new int[_sceneExactSegmentChunks.Length];
            _sceneChunkSeenStamp = 0;
            _lastDcompSceneIndexMilliseconds +=
                GpuInkZoomDiagnostics.ElapsedMilliseconds(started);
        }

        private void ReleaseDirectCompositionSceneIndex()
        {
            _sceneExactSegmentChunks =
                Array.Empty<DcompSceneSegmentChunk>();
            _sceneChunkSpatialIndex =
                new Dictionary<(int X, int Y), List<int>>();
            _sceneChunkSpatialOverflow = new List<int>();
            _sceneChunkSeen = Array.Empty<int>();
            _sceneChunkSeenStamp = 0;
            _sceneExactSegmentBounds = Array.Empty<Vector4>();
            _lastDcompSceneIndexMilliseconds = 0;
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
            _sceneExactSegmentData = null;
            ReleaseDirectCompositionSceneIndex();
            _sceneTotalSegmentsLod0 = 0;
            _sceneSourceSegments = 0;
            _cachedSceneVersion = -1;
            ReleaseDirectCompositionWorldPreviewTexture();
            ReleaseDirectCompositionTiles();
        }

        internal void InvalidateSceneCache() => ReleaseSceneCache();
        internal void ReleaseDirectCompositionPreviewTiles() => ReleaseDirectCompositionTiles();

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
            InvalidateDirectCompositionLiveAccumulation();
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

                InvalidateDirectCompositionLiveAccumulation();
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

        /// <summary>
        /// Renders an exact vector preview into a bounded screen-space dirty region.
        /// Used by the DirectComposition path so single-stroke pan/zoom/rotate only
        /// updates the union of the previous and current ink bounds instead of
        /// re-presenting the entire composition swap chain every frame.
        /// </summary>
        public bool RenderPreviewRegion(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            RawRect dirtyPx,
            Vector4 viewTransform,
            Vector4 viewTransform2)
        {
            if (!UsingDirectComposition || !CanRender)
                return false;
            dirtyPx = IntersectRect(dirtyPx, new RawRect(0, 0, _pixelWidth, _pixelHeight));
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top)
                return true;

            try
            {
                if (IsDeviceLost())
                {
                    HandleDeviceFailure();
                    return false;
                }
                if (!CanRender)
                {
                    _isHealthy = false;
                    return false;
                }

                InvalidateDirectCompositionLiveAccumulation();
                BindBasePipelineState(_pixelWidth, _pixelHeight);

                // Clear only the damaged region, then redraw every stroke clipped
                // to it with the exact preview transform.
                _context.OMSetRenderTargets(_l2WorkRtv);
                _context.OMSetBlendState(_opaqueBlendState);
                _context.RSSetScissorRect(
                    dirtyPx.Left,
                    dirtyPx.Top,
                    dirtyPx.Right - dirtyPx.Left,
                    dirtyPx.Bottom - dirtyPx.Top);
                UpdateConstantBuffer(new GpuInkDrawConstants
                {
                    ScreenWidth = _pixelWidth,
                    ScreenHeight = _pixelHeight,
                    Mode = 4,
                    RectBounds = new Vector4(
                        dirtyPx.Left,
                        dirtyPx.Top,
                        dirtyPx.Right,
                        dirtyPx.Bottom)
                });
                _context.Draw(6, 0);

                bool d2dDirty = false;
                for (int i = 0; i < items.Count; i++)
                {
                    var item = items[i];
                    DrawSingleStroke(
                        item.Entry,
                        item.Stroke,
                        viewTransform,
                        viewTransform2,
                        dirtyPx,
                        _l2WorkRtv,
                        _l2WorkTexture,
                        _pixelWidth,
                        _pixelHeight,
                        ref d2dDirty);
                }

                PresentRegion(dirtyPx);
                return _isHealthy;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] RenderPreviewRegion 失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                HandleDeviceFailure();
                return false;
            }
        }

        private void PrewarmDirectCompositionTexturePreviewPipeline()
        {
            if (!UsingDirectComposition || _l2WorkSrv == null
                || _previewSampler == null)
                return;
            try
            {
                ID3D11RenderTargetView backBufferRtv =
                    EnsureDirectCompositionBackBufferRtv();
                if (backBufferRtv == null)
                    return;

                BindBasePipelineState(_pixelWidth, _pixelHeight);
                _context.RSSetState(_noScissorRasterState);
                _context.OMSetRenderTargets(backBufferRtv);
                _context.OMSetBlendState(_opaqueBlendState);
                _context.PSSetShaderResource(3, _l2WorkSrv);
                _context.PSSetSampler(0, _previewSampler);
                UpdateConstantBuffer(new GpuInkDrawConstants
                {
                    ScreenWidth = _pixelWidth,
                    ScreenHeight = _pixelHeight,
                    Mode = 6,
                    RectBounds = new Vector4(0, 0, _pixelWidth, _pixelHeight),
                    ViewTransform = new Vector4(1f, 1f, 0f, 0f),
                    ViewTransform2 = Vector4.Zero
                });
                _context.Draw(6, 0);
                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                _context.PSSetShaderResource(3, null);
                _context.PSSetSampler(0, null);
                _context.Flush();
            }
            catch (Exception ex)
            {
                try { _context.OMSetRenderTargets((ID3D11RenderTargetView)null); } catch { }
                try { _context.PSSetShaderResource(3, null); } catch { }
                try { _context.PSSetSampler(0, null); } catch { }
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DComp 纹理预览管线预热失败: {ex.Message}",
                    LogHelper.LogType.Trace);
            }
        }

        internal bool PrepareDirectCompositionWorldPreviewTexture(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            WpfRect worldBounds,
            long sceneVersion)
        {
            if (!UsingDirectComposition || !CanRender
                || items == null || items.Count == 0
                || worldBounds.IsEmpty || worldBounds.Width <= 0 || worldBounds.Height <= 0)
                return false;
            if (IsDeviceLost())
            {
                HandleDeviceFailure();
                return false;
            }
            if (!CanRender)
                return false;

            if (HasDirectCompositionWorldPreview
                && _dcompWorldPreviewSceneVersion == sceneVersion
                && BoundsNearlyEqual(_dcompWorldPreviewBounds, worldBounds))
            {
                return true;
            }

            ReleaseDirectCompositionWorldPreviewTexture();
            ID3D11Texture2D previewTexture = null;
            ID3D11RenderTargetView previewRtv = null;
            ID3D11ShaderResourceView previewSrv = null;
            var savedDevice = _device;
            var savedD2d = _d2dL2Target;
            long diagStarted = GpuInkZoomDiagnostics.StartTiming();
            long diagBuildsBefore = _sceneCacheBuildCount;
            try
            {
                Matrix3x2 worldToTexture = BuildWorldToTextureTransform(
                    worldBounds, _pixelWidth, _pixelHeight);
                var viewTransform = new Vector4(
                    worldToTexture.M11,
                    worldToTexture.M22,
                    worldToTexture.M31,
                    worldToTexture.M32);
                var fullClip = new RawRect(0, 0, _pixelWidth, _pixelHeight);
                bool d2dDirty = false;

                previewTexture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)_pixelWidth,
                    Height = (uint)_pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                previewRtv = _device.CreateRenderTargetView(previewTexture);
                previewSrv = _device.CreateShaderResourceView(previewTexture);
                _d2dL2Target = null;

                _context.OMSetRenderTargets(previewRtv);
                _context.ClearRenderTargetView(
                    previewRtv, new Color4(0f, 0f, 0f, 0f));
                BindBasePipelineState(_pixelWidth, _pixelHeight);

                if (EnsureSceneCache(items, sceneVersion, includePreviewLods: false))
                {
                    const int lod = 0;
                    ID3D11ShaderResourceView activeSegSrv = _sceneSegSrvs[lod];
                    var runs = _sceneRuns;
                    bool sceneBound = false;
                    for (int i = 0; i < runs.Count; i++)
                    {
                        SceneRun run = runs[i];
                        if (run.IsBatched)
                        {
                            int segOffset = run.LodOffsets[lod];
                            int segCount = run.LodCounts[lod];
                            if (segCount <= 0 || activeSegSrv == null)
                                continue;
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
                            _context.OMSetRenderTargets(previewRtv);
                            _context.OMSetBlendState(_premultipliedOverBlendState);
                            _context.RSSetScissorRect(0, 0, _pixelWidth, _pixelHeight);
                            UpdateConstantBuffer(new GpuInkDrawConstants
                            {
                                ScreenWidth = _pixelWidth,
                                ScreenHeight = _pixelHeight,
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
                            DrawSingleStroke(
                                item.Entry, item.Stroke, viewTransform, Vector4.Zero,
                                fullClip, previewRtv, previewTexture,
                                _pixelWidth, _pixelHeight, ref d2dDirty);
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
                        DrawSingleStroke(
                            item.Entry, item.Stroke, viewTransform, Vector4.Zero,
                            fullClip, previewRtv, previewTexture,
                            _pixelWidth, _pixelHeight, ref d2dDirty);
                    }
                }

                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                _context.PSSetShaderResource(3, null);
                _context.Flush();

                _dcompWorldPreviewTexture = previewTexture;
                _dcompWorldPreviewSrv = previewSrv;
                _dcompWorldPreviewBounds = worldBounds;
                _dcompWorldPreviewSceneVersion = sceneVersion;
                _dcompWorldPreviewBuildCount++;
                previewTexture = null;
                previewSrv = null;

                double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(diagStarted);
                long buildsDelta = _sceneCacheBuildCount - diagBuildsBefore;
                string details =
                    $"outcome=ready items={items.Count} bounds={GpuInkZoomDiagnostics.Rect(worldBounds)} " +
                    $"pixels={_pixelWidth}x{_pixelHeight} sceneVersion={sceneVersion} " +
                    $"sceneBuilds={diagBuildsBefore}->{_sceneCacheBuildCount} buildsDelta={buildsDelta} " +
                    $"worldBuilds={_dcompWorldPreviewBuildCount} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)}";
                GpuInkZoomDiagnostics.Trace("engine-dcomp-world-preview", details);
                if (elapsed >= 40)
                    GpuInkZoomDiagnostics.Warning("engine-dcomp-world-preview-slow", details);
                return true;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DComp 世界预览纹理生成失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                HandleDeviceFailure();
                return false;
            }
            finally
            {
                try
                {
                    _context?.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context?.VSSetShaderResource(0, _pointSrv);
                    _context?.VSSetShaderResource(2, null);
                    _context?.PSSetShaderResource(3, null);
                }
                catch { }
                if (ReferenceEquals(_device, savedDevice))
                {
                    if (!ReferenceEquals(_d2dL2Target, savedD2d))
                        _d2dL2Target?.Dispose();
                    _d2dL2Target = savedD2d;
                }
                previewRtv?.Dispose();
                previewSrv?.Dispose();
                previewTexture?.Dispose();
            }
        }

        private void ReleaseDirectCompositionWorldPreviewTexture()
        {
            try { _context?.PSSetShaderResource(3, null); } catch { }
            _dcompWorldPreviewSrv?.Dispose();
            _dcompWorldPreviewSrv = null;
            _dcompWorldPreviewTexture?.Dispose();
            _dcompWorldPreviewTexture = null;
            _dcompWorldPreviewBounds = WpfRect.Empty;
            _dcompWorldPreviewSceneVersion = -1;
        }

        private static bool BoundsNearlyEqual(WpfRect first, WpfRect second)
        {
            const double epsilon = 0.01;
            return Math.Abs(first.X - second.X) <= epsilon
                && Math.Abs(first.Y - second.Y) <= epsilon
                && Math.Abs(first.Width - second.Width) <= epsilon
                && Math.Abs(first.Height - second.Height) <= epsilon;
        }

        private void ReleaseDirectCompositionTiles()
        {
            _dcompTileUnloadCount += _dcompTiles.Count;
            foreach (var pair in _dcompTiles)
            {
                DcompTileEntry tile = pair.Value;
                tile.Srv?.Dispose();
                tile.Texture?.Dispose();
            }
            _dcompTiles.Clear();
            _dcompTileCoverage.Clear();
            _dcompTileMinResidentLevel = int.MaxValue;
            _dcompTileCompactionLevel = int.MinValue;
            ReleaseDirectCompositionTilePlans();
            _dcompTileSceneVersion = -1;
            _dcompTileDpiValid = false;
            _maxDcompTilePlanMilliseconds = 0;
            _directCompositionPendingTileCount = 0;
            _directCompositionTileCapacityReached = false;
        }

        private void ReleaseDirectCompositionTilePlans()
        {
            _dcompTilePlans.Clear();
        }

        private static void DisposeDirectCompositionTile(DcompTileEntry tile)
        {
            if (tile == null)
                return;
            tile.Srv?.Dispose();
            tile.Texture?.Dispose();
        }

        private static int FloorDividePowerOfTwo(int value, int shift)
        {
            if (shift <= 0)
                return value;
            if (shift >= 31)
                return value < 0 ? -1 : 0;
            return value >> shift;
        }

        private void UpdateDirectCompositionTileCoverage(
            DcompTileEntry tile,
            double direction)
        {
            const int maxCoverageSteps = 16;
            for (int step = 0; step <= maxCoverageSteps; step++)
            {
                int level = tile.Level - step;
                if (level < -20)
                    break;
                int x = FloorDividePowerOfTwo(tile.X, step);
                int y = FloorDividePowerOfTwo(tile.Y, step);
                var key = (level, x, y);
                double delta = direction * Math.ScaleB(1.0, -2 * step);
                if (_dcompTileCoverage.TryGetValue(key, out double current))
                {
                    double next = current + delta;
                    if (next <= 1e-12)
                        _dcompTileCoverage.Remove(key);
                    else
                        _dcompTileCoverage[key] = next;
                }
                else if (delta > 0)
                {
                    _dcompTileCoverage[key] = delta;
                }
            }
        }

        private void AddDirectCompositionResidentTile(
            (int Level, int X, int Y) key,
            DcompTileEntry tile)
        {
            _dcompTiles[key] = tile;
            if (tile.Level < _dcompTileMinResidentLevel)
                _dcompTileMinResidentLevel = tile.Level;
            UpdateDirectCompositionTileCoverage(tile, 1.0);
        }

        private void RemoveDirectCompositionResidentTile(
            (int Level, int X, int Y) key,
            out DcompTileEntry removed,
            bool recomputeMinimum = true)
        {
            if (!_dcompTiles.Remove(key, out removed))
                return;
            UpdateDirectCompositionTileCoverage(removed, -1.0);
            if (!recomputeMinimum
                || removed.Level != _dcompTileMinResidentLevel)
                return;
            RecomputeDirectCompositionMinResidentLevel();
        }

        private void RecomputeDirectCompositionMinResidentLevel()
        {
            int minimum = int.MaxValue;
            foreach (var pair in _dcompTiles)
            {
                if (pair.Value.Level < minimum)
                    minimum = pair.Value.Level;
            }
            _dcompTileMinResidentLevel = minimum;
        }

        private static bool RectangleContains(WpfRect outer, WpfRect inner)
        {
            const double tolerance = 1e-6;
            return outer.Left <= inner.Left + tolerance
                && outer.Top <= inner.Top + tolerance
                && outer.Right + tolerance >= inner.Right
                && outer.Bottom + tolerance >= inner.Bottom;
        }

        private int RemoveFinerDirectCompositionTilesContainedBy(
            DcompTileEntry replacement,
            ref DcompPreviewFrameMetrics metrics)
        {
            List<(int Level, int X, int Y)> stale = null;
            foreach (var pair in _dcompTiles)
            {
                DcompTileEntry tile = pair.Value;
                if (tile.Level <= replacement.Level
                    || !RectangleContains(
                        replacement.WorldBounds, tile.WorldBounds))
                    continue;
                stale ??= new List<(int Level, int X, int Y)>();
                stale.Add(pair.Key);
            }
            if (stale == null)
                return 0;

            int removedCount = 0;
            for (int i = 0; i < stale.Count; i++)
            {
                RemoveDirectCompositionResidentTile(
                    stale[i], out DcompTileEntry removed, recomputeMinimum: false);
                if (removed == null)
                    continue;
                _dcompTilePlans.Remove(stale[i]);
                DisposeDirectCompositionTile(removed);
                _dcompTileUnloadCount++;
                metrics.UnloadedTiles++;
                removedCount++;
            }
            if (removedCount > 0)
            {
                _dcompTileCompactedCount += removedCount;
                metrics.CompactedTiles += removedCount;
                RecomputeDirectCompositionMinResidentLevel();
            }
            return removedCount;
        }

        private static bool TryGetDcompTileRasterLevel(
            Matrix modelTransform, out int level, out double rasterScale)
        {
            level = int.MinValue;
            rasterScale = 1.0;
            double determinant = modelTransform.M11 * modelTransform.M22
                - modelTransform.M12 * modelTransform.M21;
            double magnification = Math.Sqrt(Math.Abs(determinant));
            if (!double.IsFinite(magnification) || magnification <= 1e-6)
                return false;
            // Power-of-two levels keep tile grids nested. Existing tiles from the
            // previous level remain valid and are never discarded just because the
            // user crossed another raster threshold.
            double exactLevel = Math.Log(magnification, DcompTileRasterRatio);
            level = Math.Clamp((int)Math.Round(exactLevel), -20, 20);
            rasterScale = Math.Pow(DcompTileRasterRatio, level);
            return double.IsFinite(rasterScale) && rasterScale > 1e-6;
        }

        private static bool IsFiniteMatrix(Matrix matrix)
        {
            return double.IsFinite(matrix.M11) && double.IsFinite(matrix.M12)
                && double.IsFinite(matrix.M21) && double.IsFinite(matrix.M22)
                && double.IsFinite(matrix.OffsetX) && double.IsFinite(matrix.OffsetY);
        }

        private static bool IsTileCoveredByViewportBitmap(
            WpfRect tileBounds,
            Matrix tileToViewportBitmap,
            WpfRect viewportBitmapBounds)
        {
            const double tolerance = 1e-3;
            Point p0 = tileToViewportBitmap.Transform(
                new Point(tileBounds.Left, tileBounds.Top));
            Point p1 = tileToViewportBitmap.Transform(
                new Point(tileBounds.Right, tileBounds.Top));
            Point p2 = tileToViewportBitmap.Transform(
                new Point(tileBounds.Right, tileBounds.Bottom));
            Point p3 = tileToViewportBitmap.Transform(
                new Point(tileBounds.Left, tileBounds.Bottom));
            double left = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double top = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double right = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double bottom = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            return left >= viewportBitmapBounds.Left - tolerance
                && top >= viewportBitmapBounds.Top - tolerance
                && right <= viewportBitmapBounds.Right + tolerance
                && bottom <= viewportBitmapBounds.Bottom + tolerance;
        }

        private static bool IsScreenCoveredByViewportBitmap(
            Matrix viewportBitmapInverse,
            double screenWidth,
            double screenHeight,
            WpfRect viewportBitmapBounds)
        {
            if (screenWidth <= 0 || screenHeight <= 0 || viewportBitmapBounds.IsEmpty)
                return false;
            const double tolerance = 1e-3;
            Point p0 = viewportBitmapInverse.Transform(new Point(0, 0));
            Point p1 = viewportBitmapInverse.Transform(new Point(screenWidth, 0));
            Point p2 = viewportBitmapInverse.Transform(new Point(screenWidth, screenHeight));
            Point p3 = viewportBitmapInverse.Transform(new Point(0, screenHeight));
            double left = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double top = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double right = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double bottom = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            return left >= viewportBitmapBounds.Left - tolerance
                && top >= viewportBitmapBounds.Top - tolerance
                && right <= viewportBitmapBounds.Right + tolerance
                && bottom <= viewportBitmapBounds.Bottom + tolerance;
        }

        private static bool IsTileIntersectingScreen(
            WpfRect tileBounds,
            Matrix modelTransform,
            double screenWidth,
            double screenHeight)
        {
            if (tileBounds.IsEmpty || tileBounds.Width <= 0 || tileBounds.Height <= 0
                || screenWidth <= 0 || screenHeight <= 0)
                return false;

            Point p0 = modelTransform.Transform(
                new Point(tileBounds.Left, tileBounds.Top));
            Point p1 = modelTransform.Transform(
                new Point(tileBounds.Right, tileBounds.Top));
            Point p2 = modelTransform.Transform(
                new Point(tileBounds.Right, tileBounds.Bottom));
            Point p3 = modelTransform.Transform(
                new Point(tileBounds.Left, tileBounds.Bottom));
            double left = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double top = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double right = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double bottom = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            if (right <= 0 || bottom <= 0 || left >= screenWidth || top >= screenHeight)
                return false;
            if (ConvexQuadSeparated(
                    p0, p1, p2, p3,
                    -(p1.Y - p0.Y), p1.X - p0.X,
                    screenWidth, screenHeight)
                || ConvexQuadSeparated(
                    p0, p1, p2, p3,
                    -(p3.Y - p0.Y), p3.X - p0.X,
                    screenWidth, screenHeight))
                return false;
            return true;
        }

        private static bool ConvexQuadSeparated(
            Point p0,
            Point p1,
            Point p2,
            Point p3,
            double axisX,
            double axisY,
            double screenWidth,
            double screenHeight)
        {
            if (Math.Abs(axisX) + Math.Abs(axisY) <= 1e-9)
                return false;
            double d0 = p0.X * axisX + p0.Y * axisY;
            double d1 = p1.X * axisX + p1.Y * axisY;
            double d2 = p2.X * axisX + p2.Y * axisY;
            double d3 = p3.X * axisX + p3.Y * axisY;
            double tileMin = Math.Min(Math.Min(d0, d1), Math.Min(d2, d3));
            double tileMax = Math.Max(Math.Max(d0, d1), Math.Max(d2, d3));
            double sx0 = 0;
            double sx1 = screenWidth * axisX;
            double sy0 = 0;
            double sy1 = screenHeight * axisY;
            double screenMin = Math.Min(sx0, sx1) + Math.Min(sy0, sy1);
            double screenMax = Math.Max(sx0, sx1) + Math.Max(sy0, sy1);
            return tileMax <= screenMin || screenMax <= tileMin;
        }

        private static bool RectanglesOverlap(WpfRect left, WpfRect right)
        {
            return left.Left < right.Right && left.Right > right.Left
                && left.Top < right.Bottom && left.Bottom > right.Top;
        }

        private DcompTilePlan GetDirectCompositionTilePlan(
            int level,
            int tileX,
            int tileY,
            WpfRect worldBounds,
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            double pixelPadWorld)
        {
            var key = (level, tileX, tileY);
            if (_dcompTilePlans.TryGetValue(key, out DcompTilePlan cached))
                return cached;

            long planStarted = GpuInkZoomDiagnostics.StartTiming();
            int segmentCount = _sceneExactSegmentData?.Length ?? 0;
            if (_sceneRuns == null || items == null)
            {
                var emptyPlan = new DcompTilePlan();
                _dcompTilePlans[key] = emptyPlan;
                return emptyPlan;
            }

            WpfRect queryBounds = worldBounds;
            double inflate = double.IsFinite(pixelPadWorld) && pixelPadWorld > 0 ? pixelPadWorld : 0;
            if (inflate > 0)
                queryBounds.Inflate(inflate, inflate);

            if (_sceneChunkSeenStamp == int.MaxValue)
            {
                Array.Clear(_sceneChunkSeen, 0, _sceneChunkSeen.Length);
                _sceneChunkSeenStamp = 0;
            }
            int chunkStamp = ++_sceneChunkSeenStamp;
            List<int> candidateChunks = _dcompPlanChunkScratch;
            candidateChunks.Clear();

            void ConsiderChunk(int chunkIndex)
            {
                if (chunkIndex < 0
                    || chunkIndex >= _sceneExactSegmentChunks.Length
                    || _sceneChunkSeen[chunkIndex] == chunkStamp)
                    return;
                _sceneChunkSeen[chunkIndex] = chunkStamp;
                if (RectanglesOverlap(
                        _sceneExactSegmentChunks[chunkIndex].WorldBounds,
                        queryBounds))
                    candidateChunks.Add(chunkIndex);
            }

            double minCellXValue = Math.Floor(
                queryBounds.Left / DcompSceneChunkIndexCellSize);
            double maxCellXValue = Math.Floor(
                queryBounds.Right / DcompSceneChunkIndexCellSize);
            double minCellYValue = Math.Floor(
                queryBounds.Top / DcompSceneChunkIndexCellSize);
            double maxCellYValue = Math.Floor(
                queryBounds.Bottom / DcompSceneChunkIndexCellSize);
            bool querySpatialIndex =
                double.IsFinite(minCellXValue)
                && double.IsFinite(maxCellXValue)
                && double.IsFinite(minCellYValue)
                && double.IsFinite(maxCellYValue)
                && minCellXValue >= -1_000_000
                && maxCellXValue <= 1_000_000
                && minCellYValue >= -1_000_000
                && maxCellYValue <= 1_000_000
                && maxCellXValue - minCellXValue <= 128
                && maxCellYValue - minCellYValue <= 128;
            if (querySpatialIndex)
            {
                int minCellX = (int)minCellXValue;
                int maxCellX = (int)maxCellXValue;
                int minCellY = (int)minCellYValue;
                int maxCellY = (int)maxCellYValue;
                for (int y = minCellY; y <= maxCellY; y++)
                {
                    for (int x = minCellX; x <= maxCellX; x++)
                    {
                        if (!_sceneChunkSpatialIndex.TryGetValue(
                                (x, y), out List<int> indexed))
                            continue;
                        for (int i = 0; i < indexed.Count; i++)
                            ConsiderChunk(indexed[i]);
                    }
                }
            }
            else
            {
                for (int i = 0; i < _sceneExactSegmentChunks.Length; i++)
                    ConsiderChunk(i);
            }
            for (int i = 0; i < _sceneChunkSpatialOverflow.Count; i++)
                ConsiderChunk(_sceneChunkSpatialOverflow[i]);
            candidateChunks.Sort();

            List<int> candidates = _dcompPlanSegmentScratch;
            candidates.Clear();
            for (int candidateIndex = 0;
                 candidateIndex < candidateChunks.Count;
                 candidateIndex++)
            {
                DcompSceneSegmentChunk range =
                    _sceneExactSegmentChunks[candidateChunks[candidateIndex]];
                int end = Math.Min(
                    range.SegmentStart + range.SegmentCount,
                    segmentCount);
                for (int segmentIndex = range.SegmentStart;
                     segmentIndex < end;
                     segmentIndex++)
                {
                    Vector4 segmentBounds =
                        _sceneExactSegmentBounds[segmentIndex];
                    if (segmentBounds.X >= queryBounds.Right
                        || segmentBounds.Z <= queryBounds.Left
                        || segmentBounds.Y >= queryBounds.Bottom
                        || segmentBounds.W <= queryBounds.Top)
                        continue;
                    candidates.Add(segmentIndex);
                }
            }

            var plan = new DcompTilePlan(
                candidates.Count,
                Math.Min(
                    _sceneRuns.Count,
                    Math.Max(4, candidates.Count / 16 + 4)));
            _dcompTilePlans[key] = plan;

            int candidateOffset = 0;
            for (int runIndex = 0; runIndex < _sceneRuns.Count; runIndex++)
            {
                SceneRun run = _sceneRuns[runIndex];
                if (run.IsBatched)
                {
                    int start = run.LodOffsets[0];
                    int end = start + run.LodCounts[0];
                    while (candidateOffset < candidates.Count
                           && candidates[candidateOffset] < start)
                        candidateOffset++;
                    while (candidateOffset < candidates.Count
                           && candidates[candidateOffset] < end)
                    {
                        int segmentIndex = candidates[candidateOffset++];
                        int segmentOffset = plan.Segments.Count;
                        plan.Segments.Add(_sceneExactSegmentData[segmentIndex]);
                        if (plan.Runs.Count > 0)
                        {
                            int lastIndex = plan.Runs.Count - 1;
                            DcompTileRunPlan last = plan.Runs[lastIndex];
                            if (last.IsBatched
                                && last.GlobalRunOrder == runIndex
                                && last.SegmentOffset + last.SegmentCount == segmentOffset)
                            {
                                last.SegmentCount++;
                                plan.Runs[lastIndex] = last;
                                continue;
                            }
                        }
                        plan.Runs.Add(new DcompTileRunPlan
                        {
                            IsBatched = true,
                            StrokeIndex = -1,
                            SegmentOffset = segmentOffset,
                            SegmentCount = 1,
                            GlobalRunOrder = runIndex
                        });
                    }
                    continue;
                }

                if (run.StrokeIndex < 0 || run.StrokeIndex >= items.Count)
                    continue;
                WpfRect strokeBounds =
                    items[run.StrokeIndex].Entry?.DipBounds ?? WpfRect.Empty;
                if (strokeBounds.IsEmpty)
                    continue;
                strokeBounds.Inflate(Math.Max(2.0, inflate), Math.Max(2.0, inflate));
                if (!RectanglesOverlap(strokeBounds, worldBounds))
                    continue;
                plan.Runs.Add(new DcompTileRunPlan
                {
                    IsBatched = false,
                    StrokeIndex = run.StrokeIndex,
                    SegmentOffset = plan.Segments.Count,
                    SegmentCount = 0,
                    GlobalRunOrder = runIndex
                });
            }

            double elapsed = GpuInkZoomDiagnostics.ElapsedMilliseconds(planStarted);
            _lastDcompTilePlanMilliseconds = elapsed;
            if (elapsed > _maxDcompTilePlanMilliseconds)
                _maxDcompTilePlanMilliseconds = elapsed;
            string details =
                $"level={level} tile=({tileX},{tileY}) " +
                $"bounds={GpuInkZoomDiagnostics.Rect(worldBounds)} " +
                $"segments={plan.Segments.Count} runs={plan.Runs.Count} " +
                $"ms={GpuInkZoomDiagnostics.Milliseconds(elapsed)}";
            GpuInkZoomDiagnostics.Trace("engine-dcomp-tile-plan", details);
            if (elapsed >= 20)
                GpuInkZoomDiagnostics.Warning("dcomp-tile-plan-slow", details);
            return plan;
        }

        private static bool TryBuildPhysicalModelTransform(
            Matrix modelTransform,
            double dpiX,
            double dpiY,
            out Matrix3x2 physical)
        {
            double scaleX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            double scaleY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            physical = new Matrix3x2(
                (float)(modelTransform.M11 * scaleX),
                (float)(modelTransform.M12 * scaleY),
                (float)(modelTransform.M21 * scaleX),
                (float)(modelTransform.M22 * scaleY),
                (float)(modelTransform.OffsetX * scaleX),
                (float)(modelTransform.OffsetY * scaleY));
            return float.IsFinite(physical.M11) && float.IsFinite(physical.M12)
                && float.IsFinite(physical.M21) && float.IsFinite(physical.M22)
                && float.IsFinite(physical.M31) && float.IsFinite(physical.M32);
        }

        private bool PrepareDirectCompositionVisibleTiles(
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            Matrix modelTransform,
            Matrix viewportBitmapTransform,
            double dpiX,
            double dpiY,
            long sceneVersion,
            int loadBudget,
            double timeBudgetMs,
            List<DcompTileEntry> visibleTiles,
            ref DcompPreviewFrameMetrics metrics,
            out Matrix3x2 modelToPhysical)
        {
            visibleTiles.Clear();
            _directCompositionPendingTileCount = 0;
            _directCompositionCoveredTileSkipCount = 0;
            _directCompositionTileCapacityReached = false;
            metrics.ResidentBefore = _dcompTiles.Count;
            metrics.PlanCount = _dcompTilePlans.Count;
            modelToPhysical = default;
            if (items == null || items.Count == 0 || sceneVersion < 0
                || !modelTransform.HasInverse || !IsFiniteMatrix(modelTransform)
                || !TryBuildPhysicalModelTransform(
                    modelTransform, dpiX, dpiY, out modelToPhysical)
                || !TryGetDcompTileRasterLevel(
                    modelTransform, out int targetLevel, out double targetRasterScale))
                return false;

            if (_dcompTileSceneVersion != sceneVersion)
                ReleaseDirectCompositionTiles();
            if (_cachedSceneVersion != sceneVersion)
                return false;
            _dcompTileSceneVersion = sceneVersion;
            metrics.TargetLevel = targetLevel;
            metrics.TargetRasterScale = targetRasterScale;

            double scaleX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            double scaleY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            if (_dcompTileDpiValid
                && (Math.Abs(_dcompTileDpiX - scaleX) > 1e-6
                    || Math.Abs(_dcompTileDpiY - scaleY) > 1e-6))
            {
                ReleaseDirectCompositionTiles();
            }
            _dcompTileDpiX = scaleX;
            _dcompTileDpiY = scaleY;
            _dcompTileDpiValid = true;

            double tileWorldWidth =
                DcompTilePixelSize / (scaleX * targetRasterScale);
            double tileWorldHeight =
                DcompTilePixelSize / (scaleY * targetRasterScale);
            if (!(tileWorldWidth > 0) || !(tileWorldHeight > 0))
                return false;

            bool canCheckViewportCoverage = viewportBitmapTransform.HasInverse
                && IsFiniteMatrix(viewportBitmapTransform);
            Matrix viewportBitmapInverse = Matrix.Identity;
            Matrix tileToViewportBitmap = Matrix.Identity;
            var viewportBitmapBounds = new WpfRect(
                0, 0, _pixelWidth / scaleX, _pixelHeight / scaleY);
            if (canCheckViewportCoverage)
            {
                viewportBitmapInverse = viewportBitmapTransform;
                viewportBitmapInverse.Invert();
                tileToViewportBitmap = Matrix.Multiply(
                    modelTransform, viewportBitmapInverse);
            }

            double screenWidthDip = _pixelWidth / scaleX;
            double screenHeightDip = _pixelHeight / scaleY;
            _dcompTileUseClock++;
            long useClock = _dcompTileUseClock;

            long unloadStarted = GpuInkZoomDiagnostics.StartTiming();
            bool screenFullyCoveredByViewportBitmap = canCheckViewportCoverage
                && IsScreenCoveredByViewportBitmap(
                    viewportBitmapInverse,
                    screenWidthDip,
                    screenHeightDip,
                    viewportBitmapBounds);
            List<(int Level, int X, int Y)> offscreen = null;
            foreach (var pair in _dcompTiles)
            {
                if (!screenFullyCoveredByViewportBitmap
                    && IsTileIntersectingScreen(
                        pair.Value.WorldBounds,
                        modelTransform,
                        screenWidthDip,
                        screenHeightDip))
                    continue;
                offscreen ??= new List<(int Level, int X, int Y)>();
                offscreen.Add(pair.Key);
            }
            int unloadedCount = 0;
            if (offscreen != null)
            {
                for (int i = 0; i < offscreen.Count; i++)
                {
                    RemoveDirectCompositionResidentTile(
                        offscreen[i],
                        out DcompTileEntry removed,
                        recomputeMinimum: false);
                    if (removed == null)
                        continue;
                    _dcompTilePlans.Remove(offscreen[i]);
                    DisposeDirectCompositionTile(removed);
                    _dcompTileUnloadCount++;
                    unloadedCount++;
                }
                if (unloadedCount > 0)
                    RecomputeDirectCompositionMinResidentLevel();
            }
            metrics.UnloadedTiles = unloadedCount;
            metrics.UnloadMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(unloadStarted);

            int viewportTilesX = Math.Max(
                1,
                (_pixelWidth + DcompTilePixelSize - 1) / DcompTilePixelSize);
            int viewportTilesY = Math.Max(
                1,
                (_pixelHeight + DcompTilePixelSize - 1) / DcompTilePixelSize);
            int compactionThreshold = Math.Clamp(
                (int)Math.Ceiling(viewportTilesX * viewportTilesY * 2.35),
                48,
                DcompTileCompactionThreshold);

            bool HasFinerResidentTiles()
            {
                foreach (var pair in _dcompTiles)
                {
                    if (pair.Value.Level > targetLevel)
                        return true;
                }
                return false;
            }

            // Nested LOD tiles are cheap while sparse. Above the threshold,
            // replace contained fine tiles with target-level tiles so a deep
            // zoom-out cannot keep stacking hundreds of equivalent draw calls.
            bool compactVisibleTiles =
                _dcompTileCompactionLevel == targetLevel;
            if (!compactVisibleTiles
                && _dcompTiles.Count >= compactionThreshold
                && HasFinerResidentTiles())
            {
                _dcompTileCompactionLevel = targetLevel;
                compactVisibleTiles = true;
            }
            else if (!compactVisibleTiles)
            {
                _dcompTileCompactionLevel = int.MinValue;
            }
            metrics.CompactionActive = compactVisibleTiles;

            long requestStarted = GpuInkZoomDiagnostics.StartTiming();
            Matrix inverse = modelTransform;
            inverse.Invert();
            Point p0 = inverse.Transform(new Point(0, 0));
            Point p1 = inverse.Transform(new Point(screenWidthDip, 0));
            Point p2 = inverse.Transform(new Point(screenWidthDip, screenHeightDip));
            Point p3 = inverse.Transform(new Point(0, screenHeightDip));
            double viewLeft = Math.Min(Math.Min(p0.X, p1.X), Math.Min(p2.X, p3.X));
            double viewTop = Math.Min(Math.Min(p0.Y, p1.Y), Math.Min(p2.Y, p3.Y));
            double viewRight = Math.Max(Math.Max(p0.X, p1.X), Math.Max(p2.X, p3.X));
            double viewBottom = Math.Max(Math.Max(p0.Y, p1.Y), Math.Max(p2.Y, p3.Y));
            if (!double.IsFinite(viewLeft) || !double.IsFinite(viewTop)
                || !double.IsFinite(viewRight) || !double.IsFinite(viewBottom))
                return false;

            double viewCenterX = (viewLeft + viewRight) * 0.5;
            double viewCenterY = (viewTop + viewBottom) * 0.5;
            int minTileX = (int)Math.Floor(viewLeft / tileWorldWidth);
            int maxTileX = (int)Math.Ceiling(viewRight / tileWorldWidth) - 1;
            int minTileY = (int)Math.Floor(viewTop / tileWorldHeight);
            int maxTileY = (int)Math.Ceiling(viewBottom / tileWorldHeight) - 1;
            if (minTileX < -1_000_000 || maxTileX > 1_000_000
                || minTileY < -1_000_000 || maxTileY > 1_000_000
                || maxTileX - minTileX > 128 || maxTileY - minTileY > 128)
                return false;

            var requests = new List<DcompTileRequest>(64);
            var requestKeys = new HashSet<(int Level, int X, int Y)>();
            var work = new Stack<DcompTileWorkItem>(64);

            void CollectTileRequests(bool compactMode)
            {
                requests.Clear();
                requestKeys.Clear();
                work.Clear();
                _directCompositionCoveredTileSkipCount = 0;

                for (int y = minTileY; y <= maxTileY; y++)
                {
                    double tileTop = y * tileWorldHeight;
                    double tileBottom = (y + 1) * tileWorldHeight;
                    for (int x = minTileX; x <= maxTileX; x++)
                    {
                        double tileLeft = x * tileWorldWidth;
                        double tileRight = (x + 1) * tileWorldWidth;
                        work.Push(new DcompTileWorkItem(
                            targetLevel,
                            x,
                            y,
                            0,
                            new WpfRect(
                                tileLeft,
                                tileTop,
                                tileRight - tileLeft,
                                tileBottom - tileTop)));
                    }
                }

                while (work.Count > 0 && requests.Count < DcompTileMaxResident * 2)
                {
                    DcompTileWorkItem item = work.Pop();
                    if (!IsTileIntersectingScreen(
                            item.Bounds,
                            modelTransform,
                            screenWidthDip,
                            screenHeightDip))
                        continue;
                    if (screenFullyCoveredByViewportBitmap
                        || (canCheckViewportCoverage
                            && IsTileCoveredByViewportBitmap(
                                item.Bounds,
                                tileToViewportBitmap,
                                viewportBitmapBounds)))
                    {
                        _directCompositionCoveredTileSkipCount++;
                        continue;
                    }

                    bool blockedByCoarseTile = false;
                    int minResidentLevel = _dcompTileMinResidentLevel;
                    if (minResidentLevel != int.MaxValue
                        && item.Level >= minResidentLevel)
                    {
                        for (int level = item.Level;
                             level >= minResidentLevel;
                             level--)
                        {
                            int step = item.Level - level;
                            int parentX = FloorDividePowerOfTwo(item.X, step);
                            int parentY = FloorDividePowerOfTwo(item.Y, step);
                            if (_dcompTiles.ContainsKey((level, parentX, parentY)))
                            {
                                blockedByCoarseTile = true;
                                break;
                            }
                        }
                    }
                    if (blockedByCoarseTile)
                        continue;
                    if (!compactMode)
                    {
                        _dcompTileCoverage.TryGetValue(
                            (item.Level, item.X, item.Y), out double coveredFraction);
                        if (coveredFraction >= 0.999999)
                            continue;
                        if (coveredFraction > 0
                            && item.Depth < DcompTileMaxSubdivisionDepth
                            && item.Level < 20)
                        {
                            double halfWidth = item.Bounds.Width * 0.5;
                            double halfHeight = item.Bounds.Height * 0.5;
                            double leftEdge = item.Bounds.Left;
                            double topEdge = item.Bounds.Top;
                            double rightEdge = item.Bounds.Right;
                            double bottomEdge = item.Bounds.Bottom;
                            double midX = leftEdge + halfWidth;
                            double midY = topEdge + halfHeight;
                            int childLevel = item.Level + 1;
                            int childX = item.X * 2;
                            int childY = item.Y * 2;
                            work.Push(new DcompTileWorkItem(
                                childLevel, childX + 1, childY + 1, item.Depth + 1,
                                new WpfRect(midX, midY, rightEdge - midX, bottomEdge - midY)));
                            work.Push(new DcompTileWorkItem(
                                childLevel, childX, childY + 1, item.Depth + 1,
                                new WpfRect(leftEdge, midY, midX - leftEdge, bottomEdge - midY)));
                            work.Push(new DcompTileWorkItem(
                                childLevel, childX + 1, childY, item.Depth + 1,
                                new WpfRect(midX, topEdge, rightEdge - midX, midY - topEdge)));
                            work.Push(new DcompTileWorkItem(
                                childLevel, childX, childY, item.Depth + 1,
                                new WpfRect(leftEdge, topEdge,
                                    midX - leftEdge, midY - topEdge)));
                            continue;
                        }
                        if (coveredFraction > 0)
                            continue;
                    }

                    var key = (item.Level, item.X, item.Y);
                    if (!requestKeys.Add(key))
                        continue;
                    double dx = item.Bounds.X + item.Bounds.Width * 0.5 - viewCenterX;
                    double dy = item.Bounds.Y + item.Bounds.Height * 0.5 - viewCenterY;
                    requests.Add(new DcompTileRequest(
                        item.Level,
                        item.X,
                        item.Y,
                        dx * dx + dy * dy,
                        item.Bounds));
                }
            }

            CollectTileRequests(compactVisibleTiles);
            if (!compactVisibleTiles
                && _dcompTiles.Count + requests.Count >= compactionThreshold
                && HasFinerResidentTiles())
            {
                _dcompTileCompactionLevel = targetLevel;
                compactVisibleTiles = true;
                metrics.CompactionActive = true;
                CollectTileRequests(compactMode: true);
            }
            requests.Sort((left, right) => left.Distance.CompareTo(right.Distance));
            metrics.RequestedTiles = requests.Count;
            metrics.CoveredTileSkips = _directCompositionCoveredTileSkipCount;
            metrics.RequestMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(requestStarted);

            int budget = Math.Clamp(loadBudget, 0, 24);
            long loadStarted = GpuInkZoomDiagnostics.StartTiming();
            int loadedThisFrame = 0;
            for (int i = 0; i < requests.Count && budget > 0; i++)
            {
                DcompTileRequest request = requests[i];
                var key = (request.Level, request.X, request.Y);
                if (_dcompTiles.ContainsKey(key))
                    continue;
                if (_dcompTiles.Count >= DcompTileMaxResident)
                    break;
                bool planCached = _dcompTilePlans.ContainsKey(key);
                long planStarted = GpuInkZoomDiagnostics.StartTiming();
                long tileStarted = planStarted;
                double textureBefore = metrics.TextureCreateMs;
                double uploadBefore = metrics.BufferUploadMs;
                double drawBefore = metrics.TileDrawMs;
                double setupBefore = metrics.TileSetupMs;
                double finalizeBefore = metrics.TileFinalizeMs;
                double cleanupBefore = metrics.TileCleanupMs;
                double requestRasterScale = Math.Pow(DcompTileRasterRatio, request.Level);
                double pixelPadWorld = 3.0 / Math.Max(1e-3, Math.Min(scaleX, scaleY) * requestRasterScale);
                DcompTilePlan tilePlan = GetDirectCompositionTilePlan(
                    request.Level,
                    request.X,
                    request.Y,
                    request.Bounds,
                    items,
                    pixelPadWorld);
                double planMs =
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(planStarted);
                metrics.PlanMs += planMs;
                if (!planCached)
                {
                    metrics.PlansBuilt++;
                    metrics.PlanSegments += tilePlan.Segments.Count;
                }
                DcompTileEntry loaded = RenderDirectCompositionTile(
                    request.Level,
                    request.X,
                    request.Y,
                    request.Bounds,
                    items,
                    tilePlan,
                    dpiX,
                    dpiY,
                    useClock,
                    ref metrics);
                if (loaded == null)
                    break;
                double tileTotalMs =
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(tileStarted);
                if (!loaded.IsEmpty && (tileTotalMs >= 8 || planMs >= 4))
                {
                    GpuInkZoomDiagnostics.Trace(
                        "dcomp-tile-detail",
                        $"level={request.Level} tile=({request.X},{request.Y}) " +
                        $"bounds={GpuInkZoomDiagnostics.Rect(request.Bounds)} " +
                        $"planCached={planCached} planMs={GpuInkZoomDiagnostics.Milliseconds(planMs)} " +
                        $"textureMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TextureCreateMs - textureBefore)} " +
                        $"uploadMs={GpuInkZoomDiagnostics.Milliseconds(metrics.BufferUploadMs - uploadBefore)} " +
                        $"drawMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileDrawMs - drawBefore)} " +
                        $"setupMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileSetupMs - setupBefore)} " +
                        $"finalizeMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileFinalizeMs - finalizeBefore)} " +
                        $"cleanupMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileCleanupMs - cleanupBefore)} " +
                        $"totalMs={GpuInkZoomDiagnostics.Milliseconds(tileTotalMs)} " +
                        $"segments={tilePlan.Segments.Count} runs={tilePlan.Runs.Count}");
                }
                if (compactVisibleTiles)
                    RemoveFinerDirectCompositionTilesContainedBy(
                        loaded,
                        ref metrics);
                AddDirectCompositionResidentTile(key, loaded);
                budget--;
                loadedThisFrame++;
                if (loadedThisFrame >= 1
                    && GpuInkZoomDiagnostics.ElapsedMilliseconds(loadStarted)
                        >= Math.Max(1.0, timeBudgetMs))
                    break;
            }
            metrics.LoadMs = GpuInkZoomDiagnostics.ElapsedMilliseconds(loadStarted);
            metrics.LoadedTiles = loadedThisFrame;

            int pending = 0;
            foreach (var request in requests)
            {
                if (_dcompTiles.TryGetValue(
                        (request.Level, request.X, request.Y), out _))
                    continue;
                pending++;
            }

            foreach (var pair in _dcompTiles)
            {
                DcompTileEntry tile = pair.Value;
                tile.LastUsed = useClock;
                if (tile.IsEmpty || tile.Srv == null)
                    continue;
                if (canCheckViewportCoverage
                    && IsTileCoveredByViewportBitmap(
                        tile.WorldBounds,
                        tileToViewportBitmap,
                        viewportBitmapBounds))
                    continue;
                visibleTiles.Add(tile);
            }
            visibleTiles.Sort((left, right) =>
            {
                int levelCompare = left.Level.CompareTo(right.Level);
                if (levelCompare != 0)
                    return levelCompare;
                int yCompare = left.Y.CompareTo(right.Y);
                return yCompare != 0 ? yCompare : left.X.CompareTo(right.X);
            });
            bool capacityReached = pending > 0
                && _dcompTiles.Count >= DcompTileMaxResident;
            _directCompositionPendingTileCount = capacityReached ? 0 : pending;
            _directCompositionTileCapacityReached = capacityReached;
            metrics.ResidentAfter = _dcompTiles.Count;
            metrics.PlanCount = _dcompTilePlans.Count;
            metrics.PendingTiles = pending;
            metrics.CapacityReached = capacityReached;
            metrics.VisibleTiles = visibleTiles.Count;
            int residentTextures = 0;
            foreach (var pair in _dcompTiles)
            {
                if (pair.Value.Texture != null)
                    residentTextures++;
            }
            metrics.ResidentTextures = residentTextures;
            metrics.ResidentTextureBytes =
                (long)residentTextures *
                DcompTilePixelSize *
                DcompTilePixelSize *
                4L;
            if (capacityReached)
            {
                GpuInkZoomDiagnostics.WarningThrottled(
                    "dcomp-tile-capacity",
                    "dcomp-tile-capacity",
                    $"level={targetLevel} resident={_dcompTiles.Count} pending={pending} " +
                    $"max={DcompTileMaxResident} pixels={DcompTilePixelSize}",
                    500);
            }
            if (loadedThisFrame > 0)
            {
                double loadElapsed =
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(loadStarted);
                string details =
                    $"level={targetLevel} " +
                    $"scale={targetRasterScale.ToString("F4", CultureInfo.InvariantCulture)} " +
                    $"visible={visibleTiles.Count} requests={requests.Count} " +
                    $"resident={_dcompTiles.Count} pending={pending} " +
                    $"loaded={loadedThisFrame} pixels={DcompTilePixelSize} " +
                    $"plansBuilt={metrics.PlansBuilt} planSegments={metrics.PlanSegments} " +
                    $"planMs={GpuInkZoomDiagnostics.Milliseconds(metrics.PlanMs)} " +
                    $"textureMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TextureCreateMs)} " +
                    $"uploadMs={GpuInkZoomDiagnostics.Milliseconds(metrics.BufferUploadMs)} " +
                    $"drawMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileDrawMs)} " +
                    $"setupMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileSetupMs)} " +
                    $"finalizeMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileFinalizeMs)} " +
                    $"cleanupMs={GpuInkZoomDiagnostics.Milliseconds(metrics.TileCleanupMs)} " +
                    $"unloaded={metrics.UnloadedTiles} " +
                    $"compacted={metrics.CompactedTiles} " +
                    $"ms={GpuInkZoomDiagnostics.Milliseconds(loadElapsed)}";
                GpuInkZoomDiagnostics.TraceThrottled(
                    "engine-dcomp-tile-load",
                    "dcomp-tile-load",
                    details,
                    100);
                if (loadElapsed >= 12)
                    GpuInkZoomDiagnostics.WarningThrottled(
                        "dcomp-tile-load-slow",
                        "dcomp-tile-load",
                        details,
                        250);
            }
            return visibleTiles.Count > 0;
        }

        private DcompTileEntry RenderDirectCompositionTile(
            int level,
            int tileX,
            int tileY,
            WpfRect worldBounds,
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> items,
            DcompTilePlan plan,
            double dpiX,
            double dpiY,
            long useClock,
            ref DcompPreviewFrameMetrics metrics)
        {
            double rasterScale = Math.Pow(DcompTileRasterRatio, level);
            var result = new DcompTileEntry
            {
                Level = level,
                X = tileX,
                Y = tileY,
                WorldBounds = worldBounds,
                LastUsed = useClock
            };
            _dcompTileBuildCount++;
            if (plan == null || (plan.Segments.Count == 0 && plan.Runs.Count == 0))
            {
                result.IsEmpty = true;
                return result;
            }

            bool needsCoverage = false;
            for (int i = 0; i < plan.Runs.Count; i++)
            {
                if (!plan.Runs[i].IsBatched)
                {
                    needsCoverage = true;
                    break;
                }
            }

            ID3D11Texture2D texture = null;
            ID3D11RenderTargetView rtv = null;
            ID3D11ShaderResourceView srv = null;
            ID3D11Texture2D tileCovTex = null;
            ID3D11RenderTargetView tileCovRtv = null;
            ID3D11ShaderResourceView tileCovSrv = null;
            ID3D11Buffer segmentBuffer = null;
            ID3D11ShaderResourceView segmentSrv = null;
            var savedDevice = _device;
            var savedCovTex = _coverageTexture;
            var savedCovRtv = _coverageRtv;
            var savedCovSrv = _coverageSrv;
            var savedD2d = _d2dL2Target;
            try
            {
                long createStarted = GpuInkZoomDiagnostics.StartTiming();
                texture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = DcompTilePixelSize,
                    Height = DcompTilePixelSize,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                });
                rtv = _device.CreateRenderTargetView(texture);
                if (needsCoverage
                    && (_coverageTexture == null
                    || _coverageTexture.Description.Width < DcompTilePixelSize
                    || _coverageTexture.Description.Height < DcompTilePixelSize))
                {
                    tileCovTex = _device.CreateTexture2D(new Texture2DDescription
                    {
                        Width = DcompTilePixelSize,
                        Height = DcompTilePixelSize,
                        MipLevels = 1,
                        ArraySize = 1,
                        Format = Format.R8_UNorm,
                        SampleDescription = new SampleDescription(1, 0),
                        Usage = ResourceUsage.Default,
                        BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource
                    });
                    tileCovRtv = _device.CreateRenderTargetView(tileCovTex);
                    tileCovSrv = _device.CreateShaderResourceView(tileCovTex);
                    _coverageTexture = tileCovTex;
                    _coverageRtv = tileCovRtv;
                    _coverageSrv = tileCovSrv;
                }
                _d2dL2Target = null;
                metrics.TextureCreateMs +=
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(createStarted);

                long setupStarted = GpuInkZoomDiagnostics.StartTiming();
                _context.ClearRenderTargetView(rtv, new Color4(0f, 0f, 0f, 0f));
                BindBasePipelineState(DcompTilePixelSize, DcompTilePixelSize);
                metrics.TileSetupMs +=
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(setupStarted);

                double exactScaleX = dpiX * rasterScale;
                double exactScaleY = dpiY * rasterScale;
                var viewTransform = new Vector4(
                    (float)exactScaleX,
                    (float)exactScaleY,
                    (float)(-worldBounds.Left * exactScaleX),
                    (float)(-worldBounds.Top * exactScaleY));
                var fullClip = new RawRect(
                    0, 0, DcompTilePixelSize, DcompTilePixelSize);
                bool d2dDirty = false;

                if (plan.Segments.Count > 0)
                {
                    long uploadStarted = GpuInkZoomDiagnostics.StartTiming();
                    (segmentBuffer, segmentSrv) = CreateImmutableShaderBuffer(
                        CollectionsMarshal.AsSpan(plan.Segments),
                        Format.R32G32B32A32_UInt);
                    metrics.BufferUploadMs +=
                        GpuInkZoomDiagnostics.ElapsedMilliseconds(uploadStarted);
                }

                long drawStarted = GpuInkZoomDiagnostics.StartTiming();
                for (int runIndex = 0; runIndex < plan.Runs.Count; runIndex++)
                {
                    DcompTileRunPlan run = plan.Runs[runIndex];
                    if (run.IsBatched)
                    {
                        if (segmentSrv == null || run.SegmentCount <= 0)
                            continue;
                        if (d2dDirty)
                        {
                            BindBasePipelineState(
                                DcompTilePixelSize, DcompTilePixelSize);
                            d2dDirty = false;
                        }
                        _context.VSSetShaderResource(0, _scenePointSrv);
                        _context.VSSetShaderResource(2, segmentSrv);
                        _context.PSSetShaderResource(1, null);
                        _context.OMSetRenderTargets(rtv);
                        _context.OMSetBlendState(_premultipliedOverBlendState);
                        _context.RSSetScissorRect(
                            0, 0, DcompTilePixelSize, DcompTilePixelSize);
                        UpdateConstantBuffer(new GpuInkDrawConstants
                        {
                            ScreenWidth = DcompTilePixelSize,
                            ScreenHeight = DcompTilePixelSize,
                            Mode = 5,
                            BufferOffset = (uint)run.SegmentOffset,
                            ViewTransform = viewTransform,
                            ViewTransform2 = Vector4.Zero
                        });
                        _context.Draw((uint)run.SegmentCount * 6u, 0);
                    }
                    else
                    {
                        var item = items[run.StrokeIndex];
                        BindBasePipelineState(
                            DcompTilePixelSize, DcompTilePixelSize);
                        DrawSingleStroke(
                            item.Entry,
                            item.Stroke,
                            viewTransform,
                            Vector4.Zero,
                            fullClip,
                            rtv,
                            texture,
                            DcompTilePixelSize,
                            DcompTilePixelSize,
                            ref d2dDirty);
                    }
                }
                metrics.TileDrawMs +=
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(drawStarted);

                long srvStarted = GpuInkZoomDiagnostics.StartTiming();
                srv = _device.CreateShaderResourceView(texture);
                metrics.TextureCreateMs +=
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(srvStarted);
                metrics.TextureAllocations++;
                result.Texture = texture;
                result.Srv = srv;
                texture = null;
                srv = null;
                return result;
            }
            catch (Exception ex)
            {
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DComp 分块渲染失败 ({tileX},{tileY}, level={level}): {ex.Message}",
                    LogHelper.LogType.Warning);
                if (IsDeviceLost())
                    HandleDeviceFailure();
                return null;
            }
            finally
            {
                long finalizeStarted = GpuInkZoomDiagnostics.StartTiming();
                try
                {
                    _context?.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context?.VSSetShaderResource(0, _pointSrv);
                    _context?.VSSetShaderResource(2, null);
                    _context?.PSSetShaderResource(1, null);
                    _context?.PSSetShaderResource(3, null);
                }
                catch { }
                metrics.TileFinalizeMs +=
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(finalizeStarted);

                long cleanupStarted = GpuInkZoomDiagnostics.StartTiming();
                if (ReferenceEquals(_device, savedDevice))
                {
                    if (!ReferenceEquals(_d2dL2Target, savedD2d))
                        _d2dL2Target?.Dispose();
                    _d2dL2Target = savedD2d;
                    _coverageTexture = savedCovTex;
                    _coverageRtv = savedCovRtv;
                    _coverageSrv = savedCovSrv;
                }
                tileCovSrv?.Dispose();
                tileCovRtv?.Dispose();
                tileCovTex?.Dispose();
                segmentSrv?.Dispose();
                segmentBuffer?.Dispose();
                srv?.Dispose();
                rtv?.Dispose();
                texture?.Dispose();
                metrics.TileCleanupMs +=
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(cleanupStarted);
            }
        }

        private void RenderDirectCompositionTileComposite(
            ID3D11RenderTargetView backBufferRtv,
            IReadOnlyList<DcompTileEntry> visibleTiles,
            Matrix3x2 tileModelToPhysical,
            Matrix3x2 viewportToPhysical,
            WpfRect viewportCoverageBounds,
            ID3D11ShaderResourceView worldProxySrv,
            Matrix3x2 worldProxySamplingTransform,
            bool hasWorldProxy)
        {
            BindBasePipelineState(_pixelWidth, _pixelHeight);
            _context.RSSetState(_noScissorRasterState);
            _context.OMSetRenderTargets(backBufferRtv);
            _context.OMSetBlendState(_opaqueBlendState);
            _context.PSSetShaderResource(4, null);
            _context.PSSetShaderResource(5, null);
            _context.PSSetSampler(0, _previewSampler);

            var tileForward = new Vector4(
                tileModelToPhysical.M11,
                tileModelToPhysical.M22,
                tileModelToPhysical.M31,
                tileModelToPhysical.M32);
            var tileForward2 = new Vector4(
                tileModelToPhysical.M21,
                tileModelToPhysical.M12,
                0f,
                0f);

            // Draw exterior tiles first, then composite the full-resolution viewport
            // bitmap on top with matching Mode 8 quad vertices + Clamp sampler so
            // straddling coarse tiles never overwrite crisp viewport ink and the
            // viewport/tile boundary stays bit-exact without seams.
            if (hasWorldProxy || visibleTiles.Count == 0)
            {
                _context.PSSetShaderResource(3, worldProxySrv);
                UpdateConstantBuffer(new GpuInkDrawConstants
                {
                    ScreenWidth = _pixelWidth,
                    ScreenHeight = _pixelHeight,
                    Mode = 6,
                    RectBounds = new Vector4(
                        0, 0, _pixelWidth, _pixelHeight),
                    ViewTransform = new Vector4(
                        worldProxySamplingTransform.M11,
                        worldProxySamplingTransform.M22,
                        worldProxySamplingTransform.M31,
                        worldProxySamplingTransform.M32),
                    ViewTransform2 = new Vector4(
                        worldProxySamplingTransform.M21,
                        worldProxySamplingTransform.M12,
                        0f,
                        0f)
                });
                _context.Draw(6, 0);
            }
            else
            {
                _context.ClearRenderTargetView(backBufferRtv, new Color4(0f, 0f, 0f, 0f));
            }

            if (visibleTiles.Count > 0)
            {
                _context.OMSetRenderTargets(backBufferRtv);
                _context.OMSetBlendState(_opaqueBlendState);
                _context.PSSetSampler(0, _tileClampSampler ?? _previewSampler);
                _context.PSSetShaderResource(4, null);
                _context.PSSetShaderResource(5, null);
                for (int i = 0; i < visibleTiles.Count; i++)
                {
                    DcompTileEntry tile = visibleTiles[i];
                    WpfRect bounds = tile.WorldBounds;
                    _context.PSSetShaderResource(3, tile.Srv);
                    UpdateConstantBuffer(new GpuInkDrawConstants
                    {
                        ScreenWidth = _pixelWidth,
                        ScreenHeight = _pixelHeight,
                        Mode = 8,
                        RectBounds = new Vector4(
                            (float)bounds.Left,
                            (float)bounds.Top,
                            (float)bounds.Right,
                            (float)bounds.Bottom),
                        ViewTransform = tileForward,
                        ViewTransform2 = tileForward2
                    });
                    _context.Draw(6, 0);
                }
            }

            if (hasWorldProxy || visibleTiles.Count > 0)
            {
                _context.OMSetRenderTargets(backBufferRtv);
                _context.OMSetBlendState(_opaqueBlendState);
                _context.PSSetSampler(0, _tileClampSampler ?? _previewSampler);
                _context.PSSetShaderResource(3, _l2WorkSrv);
                _context.PSSetShaderResource(4, null);
                _context.PSSetShaderResource(5, null);
                var viewportForward = new Vector4(
                    viewportToPhysical.M11,
                    viewportToPhysical.M22,
                    viewportToPhysical.M31,
                    viewportToPhysical.M32);
                var viewportForward2 = new Vector4(
                    viewportToPhysical.M21,
                    viewportToPhysical.M12,
                    0f,
                    0f);
                UpdateConstantBuffer(new GpuInkDrawConstants
                {
                    ScreenWidth = _pixelWidth,
                    ScreenHeight = _pixelHeight,
                    Mode = 8,
                    RectBounds = new Vector4(
                        (float)viewportCoverageBounds.Left,
                        (float)viewportCoverageBounds.Top,
                        (float)viewportCoverageBounds.Right,
                        (float)viewportCoverageBounds.Bottom),
                    ViewTransform = viewportForward,
                    ViewTransform2 = viewportForward2
                });
                _context.Draw(6, 0);
            }
            _context.PSSetShaderResource(3, null);
            _context.PSSetShaderResource(4, null);
            _context.PSSetShaderResource(5, null);
            _context.PSSetSampler(0, null);
        }

        private static Matrix3x2 BuildWorldToTextureTransform(
            WpfRect worldBounds,
            int textureWidth,
            int textureHeight)
        {
            float scale = MathF.Min(
                textureWidth / (float)worldBounds.Width,
                textureHeight / (float)worldBounds.Height);
            float offsetX = (textureWidth - (float)worldBounds.Width * scale) * 0.5f
                - (float)worldBounds.Left * scale;
            float offsetY = (textureHeight - (float)worldBounds.Height * scale) * 0.5f
                - (float)worldBounds.Top * scale;
            return new Matrix3x2(
                scale, 0f,
                0f, scale,
                offsetX, offsetY);
        }

        /// <summary>
        /// Resamples the exact L2 ink texture through the gesture transform on the
        /// application's D3D11 device and presents the result as a flat composition
        /// frame. DWM therefore performs no 4K scale/rotate work of its own.
        /// </summary>
        internal bool RenderDirectCompositionTexturePreview(
            Matrix dipTransform,
            double dpiX,
            double dpiY,
            WpfRect? worldTextureBounds = null,
            IReadOnlyList<(Stroke Stroke, GpuStrokeCacheEntry Entry)> tileItems = null,
            Matrix? tileModelTransform = null,
            long sceneVersion = -1,
            int tileLoadBudget = DcompTileDefaultLoadBudget,
            double tileTimeBudgetMs = DcompTileRefineTimeBudgetMs)
        {
            long totalStarted = GpuInkZoomDiagnostics.StartTiming();
            var metrics = new DcompPreviewFrameMetrics
            {
                Frame = Interlocked.Increment(ref _dcompPreviewFrameSequence),
                ResidentBefore = _dcompTiles.Count,
                ResidentAfter = _dcompTiles.Count,
                PlanCount = _dcompTilePlans.Count
            };

            bool Finish(bool result)
            {
                metrics.TotalMs =
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(totalStarted);
                _lastDcompPreviewMetrics = metrics;
                return result;
            }

            if (!UsingDirectComposition || !CanRender
                || _l2WorkSrv == null || _previewSampler == null)
                return Finish(false);
            if (IsDeviceLost())
            {
                HandleDeviceFailure();
                return Finish(false);
            }
            if (!CanRender)
                return Finish(false);

            double scaleX = dpiX > 0 && double.IsFinite(dpiX) ? dpiX : 1.0;
            double scaleY = dpiY > 0 && double.IsFinite(dpiY) ? dpiY : 1.0;
            var physical = new Matrix3x2(
                (float)dipTransform.M11,
                (float)(dipTransform.M12 * scaleY / scaleX),
                (float)(dipTransform.M21 * scaleX / scaleY),
                (float)dipTransform.M22,
                (float)(dipTransform.OffsetX * scaleX),
                (float)(dipTransform.OffsetY * scaleY));
            if (!float.IsFinite(physical.M11) || !float.IsFinite(physical.M12)
                || !float.IsFinite(physical.M21) || !float.IsFinite(physical.M22)
                || !float.IsFinite(physical.M31) || !float.IsFinite(physical.M32)
                || !Matrix3x2.Invert(physical, out Matrix3x2 inverse))
                return Finish(false);
            Matrix3x2 viewportSamplingTransform = inverse;
            Matrix3x2 proxySamplingTransform = inverse;
            ID3D11ShaderResourceView proxySrv = _l2WorkSrv;
            bool hasWorldProxy = worldTextureBounds.HasValue;
            if (worldTextureBounds.HasValue)
            {
                WpfRect worldBounds = worldTextureBounds.Value;
                if (worldBounds.IsEmpty || worldBounds.Width <= 0 || worldBounds.Height <= 0)
                    return Finish(false);
                if (!HasDirectCompositionWorldPreview
                    || _dcompWorldPreviewSceneVersion != _cachedSceneVersion
                    || !BoundsNearlyEqual(_dcompWorldPreviewBounds, worldBounds))
                    return Finish(false);
                proxySrv = _dcompWorldPreviewSrv;
                Matrix3x2 viewportPixelsToTexture = Matrix3x2.CreateScale(
                    (float)(1.0 / scaleX), (float)(1.0 / scaleY));
                Matrix3x2 worldToTexture = BuildWorldToTextureTransform(
                    worldBounds, _pixelWidth, _pixelHeight);
                proxySamplingTransform =
                    inverse * viewportPixelsToTexture * worldToTexture;
            }

            var visibleTiles = new List<DcompTileEntry>();
            Matrix3x2 tilePhysical = default;
            long prepareStarted = GpuInkZoomDiagnostics.StartTiming();
            bool preparedTiles = tileItems != null
                && PrepareDirectCompositionVisibleTiles(
                    tileItems,
                    tileModelTransform ?? Matrix.Identity,
                    dipTransform,
                    scaleX,
                    scaleY,
                    sceneVersion,
                    tileLoadBudget,
                    tileTimeBudgetMs,
                    visibleTiles,
                    ref metrics,
                    out tilePhysical);
            metrics.PrepareMs =
                GpuInkZoomDiagnostics.ElapsedMilliseconds(prepareStarted);
            metrics.VisibleTiles = visibleTiles.Count;
            if (tileItems == null || sceneVersion < 0)
                _directCompositionPendingTileCount = 0;
            bool tileComposite = hasWorldProxy || preparedTiles;
            Matrix3x2 viewportPhysical = default;
            var viewportCoverageBounds = new WpfRect(
                0, 0, _pixelWidth / scaleX, _pixelHeight / scaleY);
            if (tileComposite)
            {
                TryBuildPhysicalModelTransform(
                    dipTransform, scaleX, scaleY, out viewportPhysical);
            }

            try
            {
                long compositeStarted = GpuInkZoomDiagnostics.StartTiming();
                ID3D11RenderTargetView backBufferRtv = EnsureDirectCompositionBackBufferRtv();
                if (backBufferRtv == null)
                    return Finish(false);

                var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
                if (tileComposite)
                {
                    RenderDirectCompositionTileComposite(
                        backBufferRtv,
                        visibleTiles,
                        tilePhysical,
                        viewportPhysical,
                        viewportCoverageBounds,
                        proxySrv,
                        proxySamplingTransform,
                        hasWorldProxy);
                }
                else
                {
                    BindBasePipelineState(_pixelWidth, _pixelHeight);
                    _context.RSSetState(_noScissorRasterState);
                    _context.OMSetRenderTargets(backBufferRtv);
                    _context.OMSetBlendState(_opaqueBlendState);
                    _context.PSSetShaderResource(3, proxySrv);
                    _context.PSSetShaderResource(4, null);
                    _context.PSSetShaderResource(5, null);
                    _context.PSSetSampler(0, _previewSampler);
                    UpdateConstantBuffer(new GpuInkDrawConstants
                    {
                        ScreenWidth = _pixelWidth,
                        ScreenHeight = _pixelHeight,
                        Mode = 6,
                        RectBounds = new Vector4(
                            0, 0, _pixelWidth, _pixelHeight),
                        ViewTransform = new Vector4(
                            proxySamplingTransform.M11,
                            proxySamplingTransform.M22,
                            proxySamplingTransform.M31,
                            proxySamplingTransform.M32),
                        ViewTransform2 = new Vector4(
                            proxySamplingTransform.M21,
                            proxySamplingTransform.M12,
                            0f,
                            0f)
                    });
                    _context.Draw(6, 0);
                    _context.PSSetShaderResource(3, null);
                    _context.PSSetShaderResource(4, null);
                    _context.PSSetShaderResource(5, null);
                    _context.PSSetSampler(0, null);
                }
                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                metrics.CompositeMs =
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(compositeStarted);

                long presentStarted = GpuInkZoomDiagnostics.StartTiming();
                long skippedBefore =
                    _dcompPresenter?.SkippedPresentCount ?? 0;
                bool presented = PresentWindowFrame(
                        null,
                        fullRect,
                        forceFullFrame: true,
                        transformAfterPresent: null,
                        restoreSelectionAfterPresent: false,
                        dpiX: 1.0,
                        dpiY: 1.0,
                        sourceAlreadyInBackBuffer: true,
                        allowPresentSkip: true);
                metrics.PresentMs =
                    GpuInkZoomDiagnostics.ElapsedMilliseconds(presentStarted);
                if ((_dcompPresenter?.SkippedPresentCount ?? 0) > skippedBefore)
                    metrics.PresentSkipped = 1;
                if (!presented)
                {
                    FallbackFromDirectComposition(
                        ActivePresentationFailure
                        ?? "texture preview Present1 failed");
                    return Finish(false);
                }

                if (metrics.PresentSkipped == 0)
                {
                    _presentNeedsFullBlit = false;
                    _dcompLiveLastBoundsValid = false;
                    _dcompLiveLastBoundsPx = default;
                }
                return Finish(true);
            }
            catch (Exception ex)
            {
                try { _context.PSSetShaderResource(3, null); } catch { }
                try { _context.PSSetShaderResource(4, null); } catch { }
                try { _context.PSSetShaderResource(5, null); } catch { }
                try { _context.PSSetSampler(0, null); } catch { }
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DComp 纹理预览失败: {ex.Message}", LogHelper.LogType.Warning);
                FallbackFromDirectComposition(ex.Message);
                return Finish(false);
            }
        }

        private ID3D11Texture2D CreateSelectionTexture(
            byte[] pixels,
            int pixelWidth,
            int pixelHeight,
            out ID3D11ShaderResourceView shaderResourceView)
        {
            shaderResourceView = null;
            if (pixels == null || pixelWidth <= 0 || pixelHeight <= 0)
                throw new ArgumentException("Selection preview bitmap is empty.");
            int expectedLength = checked(pixelWidth * pixelHeight * 4);
            if (pixels.Length < expectedLength)
                throw new ArgumentException("Selection preview pixel buffer is too small.");

            ID3D11Texture2D texture = null;
            try
            {
                texture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)pixelWidth,
                    Height = (uint)pixelHeight,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm,
                    SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource
                });
                uint rowPitch = (uint)(pixelWidth * 4);
                _context.UpdateSubresource(
                    pixels.AsSpan(0, expectedLength),
                    texture,
                    0,
                    rowPitch,
                    rowPitch * (uint)pixelHeight,
                    null);
                shaderResourceView = _device.CreateShaderResourceView(texture);
                return texture;
            }
            catch
            {
                shaderResourceView?.Dispose();
                shaderResourceView = null;
                texture?.Dispose();
                throw;
            }
        }

        private bool RenderDirectCompositionSelectionPreview(
            Matrix selectionTransform,
            double dpiX,
            double dpiY)
        {
            if (!UsingDirectComposition || !CanRender
                || !_dcompSelectionPreviewActive
                || _dcompSelectionSelectedSrv == null
                || _previewSampler == null)
                return false;
            if (IsDeviceLost())
            {
                HandleDeviceFailure();
                return false;
            }
            if (!CanRender)
                return false;

            try
            {
                ID3D11RenderTargetView backBufferRtv = EnsureDirectCompositionBackBufferRtv();
                if (backBufferRtv == null)
                    return false;

                var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
                _context.ClearRenderTargetView(
                    backBufferRtv, new Color4(0f, 0f, 0f, 0f));
                BindBasePipelineState(_pixelWidth, _pixelHeight);
                _context.RSSetState(_noScissorRasterState);
                _context.OMSetRenderTargets(backBufferRtv);
                _context.OMSetBlendState(_premultipliedOverBlendState);
                _context.PSSetSampler(0, _previewSampler);

                if (_dcompSelectionBaseSrv != null)
                {
                    DrawSelectionBitmapToBackBuffer(
                        _dcompSelectionBaseSrv,
                        _dcompSelectionBasePixelWidth,
                        _dcompSelectionBasePixelHeight,
                        _dcompSelectionBaseBounds,
                        Matrix.Identity,
                        dpiX,
                        dpiY);
                }
                DrawSelectionBitmapToBackBuffer(
                    _dcompSelectionSelectedSrv,
                    _dcompSelectionSelectedPixelWidth,
                    _dcompSelectionSelectedPixelHeight,
                    _dcompSelectionSelectedBounds,
                    selectionTransform,
                    dpiX,
                    dpiY);

                _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                _context.PSSetShaderResource(3, null);
                _context.PSSetSampler(0, null);

                if (!PresentWindowFrame(
                        null,
                        fullRect,
                        forceFullFrame: true,
                        transformAfterPresent: null,
                        restoreSelectionAfterPresent: false,
                        dpiX: 1.0,
                        dpiY: 1.0,
                        sourceAlreadyInBackBuffer: true))
                {
                    FallbackFromDirectComposition(
                        ActivePresentationFailure
                        ?? "selection preview Present1 failed");
                    return false;
                }

                _presentNeedsFullBlit = false;
                _dcompLiveLastBoundsValid = false;
                _dcompLiveLastBoundsPx = default;
                return true;
            }
            catch (Exception ex)
            {
                try { _context.PSSetShaderResource(3, null); } catch { }
                try { _context.PSSetSampler(0, null); } catch { }
                LogHelper.WriteLogToFile(
                    $"[GpuInk] DComp 选区纹理预览失败: {ex.Message}",
                    LogHelper.LogType.Warning);
                FallbackFromDirectComposition(ex.Message);
                return false;
            }
        }

        private void DrawSelectionBitmapToBackBuffer(
            ID3D11ShaderResourceView bitmapSrv,
            int pixelWidth,
            int pixelHeight,
            WpfRect bounds,
            Matrix dipTransform,
            double dpiX,
            double dpiY)
        {
            Matrix3x2 physical = BuildBitmapToScreenTransform(
                bounds,
                pixelWidth,
                pixelHeight,
                dipTransform,
                dpiX,
                dpiY);
            if (!Matrix3x2.Invert(physical, out Matrix3x2 inverse))
                throw new ArgumentException("Selection transform is singular.");

            _context.PSSetShaderResource(3, bitmapSrv);
            UpdateConstantBuffer(new GpuInkDrawConstants
            {
                ScreenWidth = _pixelWidth,
                ScreenHeight = _pixelHeight,
                Mode = 7,
                Color = new Vector4(pixelWidth, pixelHeight, 0f, 0f),
                RectBounds = new Vector4(0, 0, _pixelWidth, _pixelHeight),
                ViewTransform = new Vector4(
                    inverse.M11, inverse.M22, inverse.M31, inverse.M32),
                ViewTransform2 = new Vector4(
                    inverse.M21, inverse.M12, 0f, 0f)
            });
            _context.Draw(6, 0);
        }

        private static Matrix3x2 BuildBitmapToScreenTransform(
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

        private void ReleaseDirectCompositionSelectionResources()
        {
            try { _context?.PSSetShaderResource(3, null); } catch { }
            _dcompSelectionBaseSrv?.Dispose();
            _dcompSelectionBaseSrv = null;
            _dcompSelectionSelectedSrv?.Dispose();
            _dcompSelectionSelectedSrv = null;
            _dcompSelectionBaseTexture?.Dispose();
            _dcompSelectionBaseTexture = null;
            _dcompSelectionSelectedTexture?.Dispose();
            _dcompSelectionSelectedTexture = null;
            _dcompSelectionBaseBounds = WpfRect.Empty;
            _dcompSelectionSelectedBounds = WpfRect.Empty;
            _dcompSelectionBasePixelWidth = 0;
            _dcompSelectionBasePixelHeight = 0;
            _dcompSelectionSelectedPixelWidth = 0;
            _dcompSelectionSelectedPixelHeight = 0;
            _dcompSelectionPreviewActive = false;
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
            var savedDevice = _device;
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
                if (ReferenceEquals(_device, savedDevice))
                {
                    if (!ReferenceEquals(_d2dL2Target, savedD2d))
                        _d2dL2Target?.Dispose();
                    _d2dL2Target = savedD2d;
                    _coverageTexture = savedCovTex;
                    _coverageRtv = savedCovRtv;
                    _coverageSrv = savedCovSrv;
                }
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
            var savedDevice = _device;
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
                if (ReferenceEquals(_device, savedDevice))
                {
                    if (!ReferenceEquals(_d2dL2Target, savedD2d))
                        _d2dL2Target?.Dispose();
                    _d2dL2Target = savedD2d;
                    _coverageTexture = savedCovTex;
                    _coverageRtv = savedCovRtv;
                    _coverageSrv = savedCovSrv;
                }
                offscreenStaging?.Dispose();
                offscreenCovSrv?.Dispose();
                offscreenCovRtv?.Dispose();
                offscreenCovTex?.Dispose();
                offscreenRtv?.Dispose();
                offscreenTex?.Dispose();
            }
        }

        internal byte[] ReadBackL2Pixels()
            => ReadBackTexturePixels(_l2WorkTexture);

        internal byte[] ReadBackDirectCompositionWorldPreviewPixels()
            => ReadBackTexturePixels(_dcompWorldPreviewTexture);

        internal byte[] ReadBackDirectCompositionTilePixelsAt(
            Point modelPoint, out WpfRect worldBounds)
        {
            DcompTileEntry best = null;
            foreach (DcompTileEntry tile in _dcompTiles.Values)
            {
                if (tile == null || tile.IsEmpty || tile.Texture == null
                    || tile.Srv == null || !tile.WorldBounds.Contains(modelPoint))
                    continue;
                if (best == null || tile.LastUsed > best.LastUsed)
                    best = tile;
            }
            if (best == null)
            {
                worldBounds = WpfRect.Empty;
                return null;
            }
            worldBounds = best.WorldBounds;
            return ReadBackTexturePixels(best.Texture);
        }

        private byte[] ReadBackTexturePixels(ID3D11Texture2D sourceTexture)
        {
            if (!IsHealthy || sourceTexture == null || _pixelWidth <= 0 || _pixelHeight <= 0)
                return null;
            int width = (int)sourceTexture.Description.Width;
            int height = (int)sourceTexture.Description.Height;
            if (width <= 0 || height <= 0)
                return null;
            using var tempStaging = _device.CreateTexture2D(new Texture2DDescription
            {
                Width = (uint)width,
                Height = (uint)height,
                MipLevels = 1,
                ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm,
                SampleDescription = new SampleDescription(1, 0),
                Usage = ResourceUsage.Staging,
                BindFlags = BindFlags.None,
                CPUAccessFlags = CpuAccessFlags.Read
            });
            _context.CopyResource(tempStaging, sourceTexture);
            var mapped = _context.Map(tempStaging, 0, MapMode.Read);
            try
            {
                int rowBytes = width * 4;
                byte[] pixels = new byte[rowBytes * height];
                unsafe
                {
                    byte* src = (byte*)mapped.DataPointer;
                    for (int y = 0; y < height; y++)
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
            ref bool d2dDirty,
            int pointStartIndex = 0,
            int pointCount = -1,
            WpfRect? overrideBounds = null)
        {
            if (entry == null || entry.IsEmpty) return default;

            WpfRect b = overrideBounds ?? entry.DipBounds;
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

            if (!double.IsFinite(x0) || !double.IsFinite(y0)
                || !double.IsFinite(x1) || !double.IsFinite(y1))
                return default;
            if (x1 + 2.0 <= clipPx.Left || x0 - 2.0 >= clipPx.Right
                || y1 + 2.0 <= clipPx.Top || y0 - 2.0 >= clipPx.Bottom)
                return default;
            int left = ClampDoubleToInt(Math.Floor(x0) - 2.0, clipPx.Left, clipPx.Right);
            int top = ClampDoubleToInt(Math.Floor(y0) - 2.0, clipPx.Top, clipPx.Bottom);
            int right = ClampDoubleToInt(Math.Ceiling(x1) + 2.0, clipPx.Left, clipPx.Right);
            int bottom = ClampDoubleToInt(Math.Ceiling(y1) + 2.0, clipPx.Top, clipPx.Bottom);
            RawRect strokeClip = new RawRect(left, top, right, bottom);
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
            int entryPointCount = entry.PointCount;
            int startIndex = Math.Clamp(pointStartIndex, 0, entryPointCount);
            int endIndex = pointCount < 0
                ? entryPointCount
                : Math.Min(entryPointCount, startIndex + pointCount);
            if (endIndex - startIndex < 2)
                return default;

            while (startIndex < endIndex - 1)
            {
                int remaining = endIndex - startIndex;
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

            // Pass 3: Resolve coverage texture onto L2 using premultiplied source-over
            // (or premultiplied destination-out for UInk 1.1 Erase Ink strokes).
            float effectiveOpacity = entry.EffectiveOpacity;
            _context.OMSetRenderTargets(targetRtv);
            _context.PSSetShaderResource(1, _coverageSrv);
            _context.OMSetBlendState(entry.IsErase ? _destinationOutBlendState : _premultipliedOverBlendState);
            UpdateConstantBuffer(new GpuInkDrawConstants
            {
                ScreenWidth = targetW,
                ScreenHeight = targetH,
                Mode = 3,
                Color = entry.IsErase
                    ? new Vector4(0f, 0f, 0f, effectiveOpacity)
                    : new Vector4(entry.Color.R / 255f, entry.Color.G / 255f, entry.Color.B / 255f, effectiveOpacity),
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

            PathGeometry flattened;
            if (wpfGeom is PathGeometry existingPath
                && (existingPath.Transform == null || existingPath.Transform.Value.IsIdentity)
                && AreAllPathSegmentsLinear(existingPath))
            {
                flattened = existingPath;
            }
            else
            {
                double viewDet = Math.Abs((double)viewTransform.X * viewTransform.Y
                    - (double)viewTransform2.X * viewTransform2.Y);
                double viewScale = double.IsFinite(viewDet) && viewDet > 0 ? Math.Sqrt(viewDet) : 1.0;
                double flattenTolerance = Math.Clamp(0.25 / Math.Max(1.0, viewScale), 0.01, 0.25);
                flattened = wpfGeom.GetFlattenedPathGeometry(flattenTolerance, ToleranceType.Absolute);
            }
            if (flattened == null || flattened.Figures.Count == 0) return;

            if (_d2dFactory == null)
                _d2dFactory = D2D1.D2D1CreateFactory<ID2D1Factory>(Vortice.Direct2D1.FactoryType.SingleThreaded);

            bool targetIsL2 = ReferenceEquals(targetTex, _l2WorkTexture);
            ID2D1RenderTarget d2dTarget;
            ID2D1RenderTarget transientTarget = null;
            if (targetIsL2)
            {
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
                d2dTarget = _d2dL2Target;
            }
            else
            {
                using var dxgiSurface = targetTex.QueryInterface<IDXGISurface>();
                var rtProps = new RenderTargetProperties(
                    RenderTargetType.Default,
                    new D2DPixelFormat(Format.B8G8R8A8_UNorm, AlphaMode.Premultiplied),
                    96f, 96f,
                    RenderTargetUsage.None,
                    Vortice.Direct2D1.FeatureLevel.Default);
                transientTarget = _d2dFactory.CreateDxgiSurfaceRenderTarget(dxgiSurface, rtProps);
                d2dTarget = transientTarget;
            }

            // Unbind RTVs before D2D renders to the DXGI surface.
            _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
            _context.PSSetShaderResource(1, null);

            try
            {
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
                    entry.EffectiveOpacity);
                using var brush = d2dTarget.CreateSolidColorBrush(brushColor);

                bool clipPushed = false;
                d2dTarget.BeginDraw();
                try
                {
                    d2dTarget.Transform = Matrix3x2.Identity;
                    d2dTarget.PushAxisAlignedClip(
                        new RawRectF(clipPx.Left, clipPx.Top, clipPx.Right, clipPx.Bottom),
                        AntialiasMode.Aliased);
                    clipPushed = true;
                    d2dTarget.Transform = new Matrix3x2(
                        viewTransform.X, viewTransform2.Y,
                        viewTransform2.X, viewTransform.Y,
                        viewTransform.Z, viewTransform.W);
                    d2dTarget.FillGeometry(d2dPath, brush);
                }
                finally
                {
                    if (clipPushed)
                        d2dTarget.PopAxisAlignedClip();
                    Result endResult = d2dTarget.EndDraw();
                    const int D2DERR_RECREATE_TARGET = unchecked((int)0x8899000C);
                    if (targetIsL2 && endResult.Code == D2DERR_RECREATE_TARGET)
                    {
                        _d2dL2Target?.Dispose();
                        _d2dL2Target = null;
                    }
                }
            }
            finally
            {
                transientTarget?.Dispose();
            }
        }

        private static bool AreAllPathSegmentsLinear(PathGeometry path)
        {
            for (int f = 0; f < path.Figures.Count; f++)
            {
                var segs = path.Figures[f].Segments;
                for (int s = 0; s < segs.Count; s++)
                {
                    if (segs[s] is not LineSegment && segs[s] is not PolyLineSegment)
                        return false;
                }
            }
            return true;
        }

        private void PresentRegion(RawRect dirtyPx)
        {
            if (UsingDirectComposition)
            {
                if (_dcompLiveLastBoundsValid)
                {
                    dirtyPx = UnionRect(dirtyPx, _dcompLiveLastBoundsPx);
                    _dcompLiveLastBoundsValid = false;
                    _dcompLiveLastBoundsPx = default;
                }
                InvalidateDirectCompositionLiveAccumulation();
                var fullRect = new RawRect(0, 0, _pixelWidth, _pixelHeight);
                RawRect frameDirty = _presentNeedsFullBlit
                    ? fullRect
                    : IntersectRect(dirtyPx, fullRect);
                Matrix? pendingTransform = _pendingDcompTransformAfterPresent;
                bool forceAtomicSelectionHandoff =
                    _restoreDcompSelectionAfterNextPresent;
                var wetInkHandoff = _pendingDcompWetInkHandoff;
                _pendingDcompWetInkHandoff = null;
                bool forceAtomicHandoff = forceAtomicSelectionHandoff || wetInkHandoff != null;
                if (forceAtomicHandoff)
                    frameDirty = fullRect;
                bool presented = PresentWindowFrame(
                    _l2WorkTexture,
                    frameDirty,
                    forceFullFrame: _presentNeedsFullBlit
                        || forceAtomicHandoff,
                    transformAfterPresent: pendingTransform,
                    restoreSelectionAfterPresent:
                        _restoreDcompSelectionAfterNextPresent,
                    dpiX: _pendingDcompDpiX,
                    dpiY: _pendingDcompDpiY,
                    sourceAlreadyInBackBuffer: false,
                    forceAtomicHandoff: forceAtomicHandoff,
                    handoff: wetInkHandoff);
                if (presented)
                {
                    _pendingDcompTransformAfterPresent = null;
                    bool restoreSelection =
                        _restoreDcompSelectionAfterNextPresent;
                    _restoreDcompSelectionAfterNextPresent = false;
                    if (restoreSelection)
                        ReleaseDirectCompositionSelectionResources();
                    _presentNeedsFullBlit = false;
                    ReleaseStaleDirectCompositionBackBufferView();
                    return;
                }

                wetInkHandoff?.Cancel();
                FallbackFromDirectComposition(
                    ActivePresentationFailure ?? "Present1 returned no frame");
                dirtyPx = fullRect;
            }

            if (_nonDcompLiveLastBoundsValid)
            {
                dirtyPx = UnionRect(dirtyPx, _nonDcompLiveLastBoundsPx);
                _nonDcompLiveLastBoundsValid = false;
                _nonDcompLiveLastBoundsPx = default;
            }

            PresentSourceTextureRegion(_l2WorkTexture, dirtyPx);
        }

        private void PresentSourceTextureRegion(ID3D11Texture2D sourceTexture, RawRect dirtyPx)
        {
            if (sourceTexture == null) return;
            if (UsingNativeHwndPresentation)
            {
                if (_hwndPresenter.Present(sourceTexture, dirtyPx, forceFullFrame: true))
                {
                    _presentNeedsFullBlit = false;
                    return;
                }

                FallbackFromNativeHwndPresentation(
                    ActivePresentationFailure ?? "HWND Present returned no frame");
                if (_pixelWidth <= 0 || _pixelHeight <= 0)
                    return;
                dirtyPx = new RawRect(0, 0, _pixelWidth, _pixelHeight);
            }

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
                    PresentViaD3DImage(sourceTexture, dirtyPx);
                    return;
                }
            }

            PresentViaWriteableBitmap(sourceTexture, dirtyPx);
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

        private void PresentViaD3DImage(ID3D11Texture2D sourceTexture, RawRect dirtyPx)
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
                    _context.CopyResource(_l2PresentTexture, sourceTexture);
                }
                else
                {
                    var box = new Box(dirtyPx.Left, dirtyPx.Top, 0, dirtyPx.Right, dirtyPx.Bottom, 1);
                    _context.CopySubresourceRegion(_l2PresentTexture, 0, (uint)dirtyPx.Left, (uint)dirtyPx.Top, 0, sourceTexture, 0, box);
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

        private void PresentViaWriteableBitmap(ID3D11Texture2D sourceTexture, RawRect dirtyPx)
        {
            dirtyPx = ExpandDirtyRect(dirtyPx);
            if (dirtyPx.Right <= dirtyPx.Left || dirtyPx.Bottom <= dirtyPx.Top) return;
            if (_writeableBitmap == null || _stagingTexture == null) return;

            var box = new Box(dirtyPx.Left, dirtyPx.Top, 0, dirtyPx.Right, dirtyPx.Bottom, 1);
            _context.CopySubresourceRegion(_stagingTexture, 0, (uint)dirtyPx.Left, (uint)dirtyPx.Top, 0, sourceTexture, 0, box);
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
                if ((spins & 15) == 15 && IsDeviceLost())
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
            long now = Environment.TickCount64;
            while (_deviceLostRecoveryTicks.Count > 0
                   && now - _deviceLostRecoveryTicks.Peek() > DeviceRecoveryWindowMs)
            {
                _deviceLostRecoveryTicks.Dequeue();
            }
            if (_deviceLostRecoveryTicks.Count >= MaxDeviceRecoveriesPerWindow)
            {
                _lastFailureReason = "设备恢复失败";
                _isHealthy = false;
                return false;
            }
            _deviceLostRecoveryAttempted = true;
            _deviceLostRecoveryTicks.Enqueue(now);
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

        private void ReleaseSizeDependentResources(
            bool keepDCompPresenter = false,
            bool keepHwndPresenter = false)
        {
            try
            {
                if (_context != null)
                {
                    _context.OMSetRenderTargets((ID3D11RenderTargetView)null);
                    _context.PSSetShaderResource(1, null);
                    _context.PSSetShaderResource(3, null);
                    _context.VSSetShaderResource(0, null);
                    _context.VSSetShaderResource(2, null);
                    WaitForGpuCompletionBounded();
                    _context.ClearState();
                    _context.Flush();
                }
            }
            catch { }
            _pendingDcompTransformAfterPresent = null;
            _restoreDcompSelectionAfterNextPresent = false;
            ReleaseDirectCompositionSelectionResources();
            ReleaseDirectCompositionWorldPreviewTexture();
            ReleaseDirectCompositionTiles();
            _dcompLiveLastBoundsValid = false;
            _dcompLiveLastBoundsPx = default;
            InvalidateDirectCompositionLiveAccumulation();
            _nonDcompLiveLastBoundsValid = false;
            _nonDcompLiveLastBoundsPx = default;
            _liveCompositeRtv?.Dispose();
            _liveCompositeRtv = null;
            _liveCompositeTexture?.Dispose();
            _liveCompositeTexture = null;
            _dcompBackBufferRtv?.Dispose();
            _dcompBackBufferRtv = null;
            _dcompBackBufferRtvGeneration = -1;
            if (!keepDCompPresenter)
            {
                _usingDComp = false;
                _dcompPresenter?.Dispose();
                _dcompPresenter = null;
            }
            else
            {
                _dcompPresenter?.ClearInkContent();
            }
            if (!keepHwndPresenter)
            {
                _usingHwndPresentation = false;
                _hwndPresenter?.Dispose();
                _hwndPresenter = null;
            }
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
            _l2WorkSrv?.Dispose();
            _l2WorkSrv = null;
            _hwndPresenter?.ClearInkSource();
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
            _tileClampSampler?.Dispose();
            _tileClampSampler = null;
            _previewSampler?.Dispose();
            _previewSampler = null;
            _noScissorRasterState?.Dispose();
            _noScissorRasterState = null;
            _scissorRasterState?.Dispose();
            _scissorRasterState = null;
            _destinationOutBlendState?.Dispose();
            _destinationOutBlendState = null;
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
