// GpuInkCommon.hlsli
// Ported and adapted from Inkeys (https://github.com/Alan-CRL/Inkeys)
// Source: Inkeys/Drawing/Draw3/Assets/ink.hlsli
// Copyright (c) 2023-2026 AlanCRL Studio. Licensed under GPL-3.0.
// Modifications: Simplified constant buffer and point layout for InkCanvasForClass
// D3D11 GPU stroke renderer (per-stroke R8 coverage union + L2 premultiplied resolve).

cbuffer InkDrawConstants : register(b0)
{
    float screenWidth;
    float screenHeight;
    uint mode;          // 0=RoundCapsule, 1=RectNibSweep, 2=ClearCoverageRect, 3=ResolveCoverageToL2, 4=ClearL2Rect, 5=BatchedSceneSegment, 6=TransformL2Preview, 7=TransformSelectionBitmap, 8=DrawWorldTile
    uint bufferOffset;

    float4 color;          // straight RGBA
    float4 viewTransform;  // (m11, m22, offsetX, offsetY): DIP -> RT pixel
    float4 rectBounds;     // (minX, minY, maxX, maxY) in RT pixel coords
    float4 viewTransform2; // (m21, m12, 0, 0)
};

struct InkPoint
{
    float2 pos;
    float r1;
    float r2;
};

struct SceneSeg
{
    uint i0;
    uint i1;
    uint packedColor; // R=bits 0..7, G=8..15, B=16..23, A=24..31
    uint pad; // Scene segment metadata: bit31=rect nib, bits0..15=quantized nib angle
};

#ifdef USE_TYPED_BUFFERS
Buffer<float4> InkData : register(t0);
Texture2D<float> CoverageTex : register(t1);
Buffer<uint4> SceneSegs : register(t2);
Texture2D<float4> PreviewTex : register(t3);
SamplerState PreviewSampler : register(s0);
#else
StructuredBuffer<InkPoint> InkData : register(t0);
Texture2D<float> CoverageTex : register(t1);
StructuredBuffer<SceneSeg> SceneSegs : register(t2);
Texture2D<float4> PreviewTex : register(t3);
SamplerState PreviewSampler : register(s0);
#endif

InkPoint LoadInkPoint(uint index)
{
#ifdef USE_TYPED_BUFFERS
    float4 raw = InkData[index];
    InkPoint pt;
    pt.pos = raw.xy;
    pt.r1 = raw.z;
    pt.r2 = raw.w;
    return pt;
#else
    return InkData[index];
#endif
}

SceneSeg LoadSceneSeg(uint index)
{
#ifdef USE_TYPED_BUFFERS
    uint4 raw = SceneSegs[index];
    SceneSeg seg;
    seg.i0 = raw.x;
    seg.i1 = raw.y;
    seg.packedColor = raw.z;
    seg.pad = raw.w;
    return seg;
#else
    return SceneSegs[index];
#endif
}

struct PS_INPUT
{
    float4 pos : SV_POSITION;
    float2 pixPos : TEXCOORD0;
    float2 uv : TEXCOORD3;
    nointerpolation float4 inkColor : TEXCOORD1;

    nointerpolation float2 p1 : VAL_START;
    nointerpolation float2 p2 : VAL_END;
    nointerpolation float r1 : VAL_RAD_START;
    nointerpolation float r2 : VAL_RAD_END;
    nointerpolation float4 aux0 : VAL_AUX0;
    nointerpolation float2 aux1 : VAL_AUX1;
    nointerpolation uint mode : VAL_MODE;
    nointerpolation uint batched : TEXCOORD2;
};
