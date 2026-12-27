// GpuInkVertexShader.hlsl
// Ported and adapted from Inkeys (https://github.com/Alan-CRL/Inkeys)
// Source: Inkeys/Drawing/Draw3/Assets/inkVertexShader.hlsl
// Copyright (c) 2023-2026 AlanCRL Studio. Licensed under GPL-3.0.
// Modifications: Added viewTransform mapping from DIP to pixel space and
// constant/variable axis-aligned rectangular nib sweep modes.
//
// 编译（fxc，三套字节码共用这份源码；语义名宏必须带上，否则 VAL_* 未定义）：
//   fxc /T vs_5_0 /E main /O3 /WX /Fo GpuInkVertexShader.cso GpuInkVertexShader.hlsl                         (Feature Level 11_0+)
//   fxc /T vs_4_0 /E main /O3 /WX /Fo GpuInkVertexShader.sm4.cso GpuInkVertexShader.hlsl                     (Feature Level 10_0/10_1 StructuredBuffer)
//   fxc /T vs_4_0 /E main /O3 /WX /DUSE_TYPED_BUFFERS=1 /Fo GpuInkVertexShader.sm4.typed.cso GpuInkVertexShader.hlsl (Feature Level 10_0/10_1 Typed Buffer 回退)
//   宏：/DVAL_START=VAL_START /DVAL_END=VAL_END /DVAL_RAD_START=VAL_RAD_START /DVAL_RAD_END=VAL_RAD_END
//        /DVAL_AUX0=VAL_AUX0 /DVAL_AUX1=VAL_AUX1 /DVAL_MODE=VAL_MODE

#include "GpuInkCommon.hlsli"

static const float2 kQuadUVs[6] =
{
    float2(0, 0), float2(1, 0), float2(0, 1),
    float2(0, 1), float2(1, 0), float2(1, 1)
};

// Ported from Inkeys inkVertexShader.hlsl lines 16-45.
float3 GetEraserRectSweepPlane(float2 segment, float2 half0, float2 half1,
    float2 sideNormal, float2 localMin)
{
    float2 cornerSign = float2(sideNormal.x >= 0.0 ? 1.0 : -1.0,
        sideNormal.y >= 0.0 ? 1.0 : -1.0);
    [unroll]
    for (int cornerIndex = 0; cornerIndex < 4; ++cornerIndex)
    {
        float2 candidateSign = cornerSign * float2(
            (cornerIndex & 1) == 0 ? 1.0 : -1.0,
            (cornerIndex & 2) == 0 ? 1.0 : -1.0);
        float2 point0 = half0 * candidateSign;
        float2 point1 = segment + half1 * candidateSign;
        float2 edge = point1 - point0;
        float2 normal = float2(-edge.y, edge.x);
        if (dot(normal, sideNormal) < 0.0) normal = -normal;
        float normalLength = length(normal);
        if (normalLength <= 1e-5 || dot(normal, sideNormal) <= 0.0) continue;
        normal /= normalLength;

        float support0 = dot(abs(normal), half0);
        float support1 = dot(normal, segment) + dot(abs(normal), half1);
        if (max(support0, support1) <= dot(normal, point0) + 1e-4)
            return float3(normal, dot(normal, localMin - point0));
    }
    return float3(0.0, 0.0, -1e20);
}

PS_INPUT main(uint id : SV_VertexID)
{
    PS_INPUT output = (PS_INPUT)0;
    uint itemIndex = id / 6;
    uint vertexIndex = id % 6;
    float2 templatePos = kQuadUVs[vertexIndex];

    output.mode = mode;
    output.batched = 0;
    output.uv = templatePos;

    // Modes 2, 3, 4, 6, 7: single screen-space quad covering rectBounds.
    if (mode == 2 || mode == 3 || mode == 4 || mode == 6 || mode == 7)
    {
        float2 worldPos = lerp(rectBounds.xy, rectBounds.zw, templatePos);
        output.pos = float4(
            (worldPos.x / screenWidth) * 2.0 - 1.0,
            -((worldPos.y / screenHeight) * 2.0 - 1.0),
            0.0, 1.0);
        output.pixPos = worldPos;
        output.p1 = rectBounds.xy;
        output.p2 = rectBounds.zw;
        if (mode == 7)
            output.inkColor = color;
        return output;
    }

    // Mode 8: one world-space tile quad transformed by the current model-to-screen matrix.
    // Select exact min/max bounds per corner rather than lerp() so adjacent tiles sharing
    // tileA.Right == tileB.Left emit bit-identical vertices without 1-ULP cracks.
    if (mode == 8)
    {
        float2 worldPos = float2(
            templatePos.x < 0.5 ? rectBounds.x : rectBounds.z,
            templatePos.y < 0.5 ? rectBounds.y : rectBounds.w);
        float2 screenPos = float2(
            worldPos.x * viewTransform.x + worldPos.y * viewTransform2.x + viewTransform.z,
            worldPos.x * viewTransform2.y + worldPos.y * viewTransform.y + viewTransform.w);
        output.pos = float4(
            (screenPos.x / screenWidth) * 2.0 - 1.0,
            -((screenPos.y / screenHeight) * 2.0 - 1.0),
            0.0, 1.0);
        output.pixPos = screenPos;
        output.uv = templatePos;
        return output;
    }

    InkPoint data1;
    InkPoint data2;
    float4 vt = viewTransform;
    float4 vt2 = viewTransform2;
    bool batched = false;
    bool batchedRect = false;
    if (mode == 5)
    {
        SceneSeg seg = LoadSceneSeg(bufferOffset + itemIndex);
        data1 = LoadInkPoint(seg.i0);
        data2 = LoadInkPoint(seg.i1);
        uint c = seg.packedColor;
        output.inkColor = float4(
            (c & 0xFFu) / 255.0,
            ((c >> 8) & 0xFFu) / 255.0,
            ((c >> 16) & 0xFFu) / 255.0,
            ((c >> 24) & 0xFFu) / 255.0);
        output.batched = 1;
        batched = true;
        batchedRect = (seg.pad & 0x80000000u) != 0;
        if (batchedRect)
        {
            int nibAngle = (int)((seg.pad & 0xFFFFu) << 16) >> 16;
            float angle = (float)nibAngle * (3.14159265358979323846 / 32767.0);
            float cosA = cos(angle);
            float sinA = sin(angle);
            float a = viewTransform.x;
            float b = viewTransform2.x;
            float cc = viewTransform2.y;
            float d = viewTransform.y;
            vt = float4(
                a * cosA + b * sinA,
                -cc * sinA + d * cosA,
                viewTransform.z,
                viewTransform.w);
            vt2 = float4(
                -a * sinA + b * cosA,
                cc * cosA + d * sinA,
                viewTransform2.z,
                viewTransform2.w);
            output.mode = 1;
        }
    }
    else
    {
        uint realIndex = bufferOffset + itemIndex;
        data1 = LoadInkPoint(realIndex);
        data2 = LoadInkPoint(realIndex + 1);
    }

    float2 p1 = float2(
        data1.pos.x * vt.x + data1.pos.y * vt2.x + vt.z,
        data1.pos.x * vt2.y + data1.pos.y * vt.y + vt.w);
    float2 p2 = float2(
        data2.pos.x * vt.x + data2.pos.y * vt2.x + vt.z,
        data2.pos.x * vt2.y + data2.pos.y * vt.y + vt.w);

    // Mode 1: Swept rectangular nib rotated with the view transform (constant highlighter or variable rect nib).
    if (mode == 1 || batchedRect)
    {
        float2 axX = float2(vt.x, vt2.y);
        float2 axY = float2(vt2.x, vt.y);
        float lenX = length(axX);
        float lenY = length(axY);
        float2 u = lenX > 1e-5 ? axX / lenX : float2(1.0, 0.0);
        float2 v = float2(-u.y, u.x);
        if (dot(v, axY) < 0.0) v = -v;
        float2 p1r = float2(dot(p1, u), dot(p1, v));
        float2 p2r = float2(dot(p2, u), dot(p2, v));
        float2 absScale = float2(lenX, lenY);
        float2 half0 = float2(data1.r1, data1.r2) * absScale;
        float2 half1 = float2(data2.r1, data2.r2) * absScale;

        if (all(abs(half0 - half1) <= 1e-4))
        {
            float2 rectMin = min(p1r, p2r) - half0 - 2.0;
            float2 rectMax = max(p1r, p2r) + half0 + 2.0;
            float2 localPos = lerp(rectMin, rectMax, templatePos);
            float2 worldPos = u * localPos.x + v * localPos.y;
            output.pos = float4(
                (worldPos.x / screenWidth) * 2.0 - 1.0,
                -((worldPos.y / screenHeight) * 2.0 - 1.0),
                0.0, 1.0);
            output.pixPos = localPos;
            output.p1 = p1r;
            output.p2 = p2r;
            output.r1 = half0.x;
            output.r2 = half0.y;
            output.aux1 = float2(0.0, 0.0); // constant nib
            return output;
        }
        else
        {
            // Ported from Inkeys inkVertexShader.hlsl lines 156-184.
            float2 segment = p2r - p1r;
            bool zeroLength = dot(segment, segment) <= 1e-10;
            if (zeroLength) segment = 0.0;
            float2 localMin = min(-half0, segment - half1);
            float2 localMax = max(half0, segment + half1);
            float3 plane0 = float3(0.0, 0.0, -1e20);
            float3 plane1 = plane0;
            bool contained = all(abs(segment) + half0 <= half1) ||
                all(abs(segment) + half1 <= half0);
            if (!zeroLength && !contained)
            {
                float2 sideNormal = float2(-segment.y, segment.x);
                plane0 = GetEraserRectSweepPlane(segment, half0, half1, sideNormal, localMin);
                plane1 = GetEraserRectSweepPlane(segment, half0, half1, -sideNormal, localMin);
            }
            output.p1 = p1r + localMin;
            output.p2 = p1r + localMax;
            output.aux0 = float4(plane0.xy, plane1.xy);
            output.r1 = plane0.z;
            output.r2 = plane1.z;
            output.aux1 = float2(1.0, 0.0); // variable rect sweep
            float2 rectMin = output.p1 - 2.0;
            float2 rectMax = output.p2 + 2.0;
            float2 localPos = lerp(rectMin, rectMax, templatePos);
            float2 worldPos = u * localPos.x + v * localPos.y;
            output.pos = float4(
                (worldPos.x / screenWidth) * 2.0 - 1.0,
                -((worldPos.y / screenHeight) * 2.0 - 1.0),
                0.0, 1.0);
            output.pixPos = localPos;
            return output;
        }
    }

    // Mode 0 / Mode 5: Variable-width uneven capsule (RoundCapsule).
    // Ported from Inkeys inkVertexShader.hlsl lines 364-446.
    float det = vt.x * vt.y - vt2.x * vt2.y;
    float radiusScale = sqrt(abs(det));
    float r1 = data1.r1 * radiusScale;
    float r2 = data2.r1 * radiusScale;

    float maxRadius = max(r1, r2);
    if (batched)
    {
        float pad = maxRadius + 2.0;
        if (max(p1.x, p2.x) + pad < 0.0 ||
            min(p1.x, p2.x) - pad > screenWidth ||
            max(p1.y, p2.y) + pad < 0.0 ||
            min(p1.y, p2.y) - pad > screenHeight)
        {
            output.pos = float4(2.0, 2.0, 0.0, 1.0);
            return output;
        }
    }

    float2 segment = p2 - p1;
    float segmentLength = length(segment);
    float2 tangent = segmentLength > 0.001 ? segment / segmentLength : float2(1.0, 0.0);
    float2 normal = float2(-tangent.y, tangent.x);

    float localX = lerp(-r1 - 2.0, segmentLength + r2 + 2.0, templatePos.x);
    float localY = lerp(-maxRadius - 2.0, maxRadius + 2.0, templatePos.y);
    float2 worldPos = p1 + tangent * localX + normal * localY;

    output.pos = float4(
        (worldPos.x / screenWidth) * 2.0 - 1.0,
        -((worldPos.y / screenHeight) * 2.0 - 1.0),
        0.0, 1.0);
    output.pixPos = worldPos;
    output.p1 = p1;
    output.p2 = p2;
    output.r1 = r1;
    output.r2 = r2;
    return output;
}
