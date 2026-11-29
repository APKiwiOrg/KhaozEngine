import khaoz.fullscreen;

struct FxaaParams
{
    float4 Rcp;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<FxaaParams> Fxaa;

float luma(float3 color) { return dot(color, float3(0.299, 0.587, 0.114)); }

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float2 uv = input.uv;
    float2 inv = Fxaa.Rcp.xy;
    // Only mip zero is current. The final blit generates the mip chain after FXAA.
    float4 middle = Src.SampleLevel(Samp, uv, 0.0);
    float3 rgbNW = Src.SampleLevel(Samp, uv + float2(-1.0, -1.0) * inv, 0.0).rgb;
    float3 rgbNE = Src.SampleLevel(Samp, uv + float2( 1.0, -1.0) * inv, 0.0).rgb;
    float3 rgbSW = Src.SampleLevel(Samp, uv + float2(-1.0,  1.0) * inv, 0.0).rgb;
    float3 rgbSE = Src.SampleLevel(Samp, uv + float2( 1.0,  1.0) * inv, 0.0).rgb;
    float lM = luma(middle.rgb), lNW = luma(rgbNW), lNE = luma(rgbNE), lSW = luma(rgbSW), lSE = luma(rgbSE);
    float lMin = min(lM, min(min(lNW, lNE), min(lSW, lSE)));
    float lMax = max(lM, max(max(lNW, lNE), max(lSW, lSE)));
    float range = lMax - lMin;
    if (range < max(0.0312, lMax * 0.125)) return middle;

    float2 dir;
    dir.x = -((lNW + lNE) - (lSW + lSE));
    dir.y =  ((lNW + lSW) - (lNE + lSE));
    float dirReduce = max((lNW + lNE + lSW + lSE) * (0.25 * 0.125), 1.0 / 128.0);
    float rcpDirMin = 1.0 / (min(abs(dir.x), abs(dir.y)) + dirReduce);
    dir = clamp(dir * rcpDirMin, -8.0, 8.0) * inv;
    float3 rgbA = 0.5 * (Src.SampleLevel(Samp, uv + dir * (1.0 / 3.0 - 0.5), 0.0).rgb
                       + Src.SampleLevel(Samp, uv + dir * (2.0 / 3.0 - 0.5), 0.0).rgb);
    float3 rgbB = rgbA * 0.5 + 0.25 * (Src.SampleLevel(Samp, uv + dir * -0.5, 0.0).rgb
                                     + Src.SampleLevel(Samp, uv + dir *  0.5, 0.0).rgb);
    float lB = luma(rgbB);
    float3 outRgb = (lB < lMin || lB > lMax) ? rgbA : rgbB;
    return float4(outRgb, middle.a);
}
