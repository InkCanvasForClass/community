// GpuInkPixelShader.hlsl
// Ported and adapted from Inkeys (https://github.com/Alan-CRL/Inkeys)
// Source: Inkeys/Drawing/Draw3/Assets/inkPixelShader.hlsl
// Copyright (c) 2023-2026 AlanCRL Studio. Licensed under GPL-3.0.
// Modifications: Split into per-stroke R8 coverage-union pass (MAX blend)
// and premultiplied source-over resolve pass to L2 BGRA8 target.
//
// 编译（fxc，两套字节码共用这份源码；语义名宏必须带上，否则 VAL_* 未定义）：
//   fxc /T ps_5_0 /E main /O3 /WX /Fo GpuInkPixelShader.cso GpuInkPixelShader.hlsl      (Feature Level 11_0+)
//   fxc /T ps_4_0 /E main /O3 /WX /Fo GpuInkPixelShader.sm4.cso GpuInkPixelShader.hlsl  (Feature Level 10_0/10_1)
//   宏：/DVAL_START=VAL_START /DVAL_END=VAL_END /DVAL_RAD_START=VAL_RAD_START /DVAL_RAD_END=VAL_RAD_END
//        /DVAL_AUX0=VAL_AUX0 /DVAL_AUX1=VAL_AUX1 /DVAL_MODE=VAL_MODE

#include "GpuInkCommon.hlsli"

// Ported from Inkeys inkPixelShader.hlsl lines 9-32.
float sdUnevenCapsule_Vertical(float2 p, float r1, float r2, float h)
{
    p.x = abs(p.x);
    float distanceToInk = 0.0;
    if (abs(r1 - r2) >= h)
    {
        float useSecondCircle = step(r1, r2);
        distanceToInk = length(p - float2(0.0, h * useSecondCircle)) - max(r1, r2);
    }
    else
    {
        float b = (r1 - r2) / h;
        float a = sqrt(max(0.0, 1.0 - b * b));
        float k = dot(p, float2(-b, a));
        if (k < 0.0)
            distanceToInk = length(p) - r1;
        else if (k > a * h)
            distanceToInk = length(p - float2(0.0, h)) - r2;
        else
            distanceToInk = dot(p, float2(a, b)) - r1;
    }
    return distanceToInk;
}

// Ported from Inkeys inkPixelShader.hlsl lines 34-53.
float GetInkDist_Convex(float2 p, float2 p1, float2 p2, float r1, float r2)
{
    float2 pa = p - p1;
    float2 ba = p2 - p1;
    float h = length(ba);
    float distanceToInk = 0.0;
    if (h < 1e-5)
    {
        float useSecondCircle = step(r1, r2);
        distanceToInk = length(p - lerp(p1, p2, useSecondCircle)) - max(r1, r2);
    }
    else
    {
        float2 yAxis = ba / h;
        float2 xAxis = float2(-yAxis.y, yAxis.x);
        float2 p_local = float2(dot(pa, xAxis), dot(pa, yAxis));
        distanceToInk = sdUnevenCapsule_Vertical(p_local, r1, r2, h);
    }
    return distanceToInk;
}

// Ported from Inkeys inkPixelShader.hlsl lines 55-74.
float GetInkLocalRadius(float2 p, float2 p1, float2 p2, float r1, float r2)
{
    float2 segment = p2 - p1;
    float h = length(segment);
    if (h < 1e-5 || abs(r1 - r2) >= h)
        return max(r1, r2);
    float2 axis = segment / h;
    float2 delta = p - p1;
    float x = abs(dot(delta, float2(-axis.y, axis.x)));
    float y = dot(delta, axis);
    float b = (r1 - r2) / h;
    float a = sqrt(max(0.0, 1.0 - b * b));
    float k = -b * x + a * y;
    if (k < 0.0) return r1;
    if (k > a * h) return r2;
    if (a <= 1e-5) return max(r1, r2);
    return lerp(r1, r2, saturate((y - b * x / a) / h));
}

// Ported from Inkeys inkPixelShader.hlsl lines 76-95.
float GetFixedNibSweepDist(float2 p, float2 p1, float2 p2, float2 halfSize)
{
    float2 segment = p2 - p1;
    if (dot(segment, segment) <= 1e-10)
    {
        float2 q = abs(p - p1) - halfSize;
        return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0);
    }

    float2 centerMin = min(p1, p2);
    float2 centerMax = max(p1, p2);
    float2 axisDistance = max(centerMin - halfSize - p, p - centerMax - halfSize);
    float distanceToSweep = max(axisDistance.x, axisDistance.y);
    float2 normal = normalize(float2(-segment.y, segment.x));
    float normalSupport = dot(abs(normal), halfSize);
    distanceToSweep = max(distanceToSweep,
        abs(dot(p - p1, normal)) - normalSupport);
    return distanceToSweep;
}

// Ported from Inkeys inkPixelShader.hlsl lines 103-111.
float GetRectSweepDist(PS_INPUT input)
{
    float2 local = input.pixPos - input.p1;
    float2 axisDistance = max(-local, local - (input.p2 - input.p1));
    float distanceToSweep = max(axisDistance.x, axisDistance.y);
    return max(distanceToSweep, max(dot(input.aux0.xy, local) + input.r1,
        dot(input.aux0.zw, local) + input.r2));
}

float4 main(PS_INPUT input) : SV_TARGET
{
    // Mode 2: ClearCoverageRect, Mode 4: ClearL2Rect.
    if (input.mode == 2 || input.mode == 4)
    {
        return float4(0.0, 0.0, 0.0, 0.0);
    }

    // Mode 6: GPU resample the exact L2 ink surface through the inverse gesture
    // transform into the composition back buffer. DWM then composites a flat
    // 1:1 surface instead of transforming a 4K layer every frame.
    // Clamp inside [0.5, size - 0.5] while inside the valid texture rect so the
    // outermost 0.5 texel does not bleed transparent border color at seams with
    // adjacent exterior tiles.
    if (input.mode == 6)
    {
        float2 dst = input.pixPos;
        float2 src = float2(
            dst.x * viewTransform.x + dst.y * viewTransform2.x + viewTransform.z,
            dst.x * viewTransform2.y + dst.y * viewTransform.y + viewTransform.w);
        if (src.x < 0.0 || src.y < 0.0 || src.x > screenWidth || src.y > screenHeight)
            return float4(0.0, 0.0, 0.0, 0.0);
        float2 clampedSrc = clamp(
            src,
            float2(0.5, 0.5),
            float2(max(0.5, screenWidth - 0.5), max(0.5, screenHeight - 0.5)));
        float2 uv = clampedSrc / float2(screenWidth, screenHeight);
        return PreviewTex.Sample(PreviewSampler, uv);
    }

    // Mode 8: composite one cached world tile into the DComp preview frame.
    if (input.mode == 8)
    {
        return PreviewTex.Sample(PreviewSampler, input.uv);
    }

    // Mode 7: Resample one selection-preview bitmap through the inverse bitmap
    // matrix. color.xy carries the source texture dimensions.
    if (input.mode == 7)
    {
        float2 dst = input.pixPos;
        float2 src = float2(
            dst.x * viewTransform.x + dst.y * viewTransform2.x + viewTransform.z,
            dst.x * viewTransform2.y + dst.y * viewTransform.y + viewTransform.w);
        float2 uv = src / input.inkColor.xy;
        return PreviewTex.Sample(PreviewSampler, uv);
    }

    // Mode 3: ResolveCoverageToL2 (premultiplied source-over).
    if (input.mode == 3)
    {
        float cov = CoverageTex.Load(int3(int2(input.pos.xy), 0));
        if (cov <= 0.0)
            discard;
        float outAlpha = color.a * cov;
        if (outAlpha <= 0.0)
            discard;
        return float4(color.rgb * outAlpha, outAlpha);
    }

    float d = 0.0;
    if (input.mode == 0 || input.mode == 5)
    {
        d = GetInkDist_Convex(input.pixPos, input.p1, input.p2, input.r1, input.r2);
    }
    else
    {
        if (input.aux1.x < 0.5)
            d = GetFixedNibSweepDist(input.pixPos, input.p1, input.p2, float2(input.r1, input.r2));
        else
            d = GetRectSweepDist(input);
    }

    // Softness factor 1.5 matches Inkeys inkPixelShader.hlsl lines 628-643.
    float baseAaWidth = fwidth(d);
    float softness = 1.5;
    float aaWidth = max(baseAaWidth * softness, 1e-5);
    float alpha = 1.0 - smoothstep(-aaWidth * 0.5, aaWidth * 0.5, d);

    // Thin-line anti-aliasing from Inkeys inkPixelShader.hlsl lines 645-657.
    if ((input.mode == 0 || input.mode == 5) && min(input.r1, input.r2) < 1.0)
    {
        float thinDistance = GetInkDist_Convex(
            input.pos.xy, input.p1, input.p2, input.r1, input.r2);
        float radius = max(GetInkLocalRadius(
            input.pos.xy, input.p1, input.p2, input.r1, input.r2), 0.0);
        float nearCoverage = 1.0 - smoothstep(-0.75, 0.75, thinDistance);
        float farCoverage = 1.0 - smoothstep(-0.75, 0.75, thinDistance + 2.0 * radius);
        float thinCoverage = saturate(nearCoverage - farCoverage);
        alpha = lerp(thinCoverage, alpha, smoothstep(0.5, 1.0, radius));
    }

    if (alpha <= 0.0)
        discard;

    if (input.batched != 0)
    {
        float outAlpha = input.inkColor.a * alpha;
        if (outAlpha <= 0.0)
            discard;
        return float4(input.inkColor.rgb * outAlpha, outAlpha);
    }

    return float4(alpha, alpha, alpha, alpha);
}
