import khaoz.fullscreen;

struct SharpenParameters { float4 Params; };

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<SharpenParameters> Sharpen;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

static const float RCAS_LIMIT = 0.1875;
static const float RCAS_NO_BOUND = 0.25;
float luma2(float3 c) { return c.b * 0.5 + (c.r * 0.5 + c.g); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float2 t = Sharpen.Params.xy;
    float4 centre = Src.SampleLevel(Samp, input.uv, 0.0);
    float3 e = centre.rgb;
    float3 b = Src.SampleLevel(Samp, input.uv - float2(0.0, t.y), 0.0).rgb;
    float3 d = Src.SampleLevel(Samp, input.uv - float2(t.x, 0.0), 0.0).rgb;
    float3 f = Src.SampleLevel(Samp, input.uv + float2(t.x, 0.0), 0.0).rgb;
    float3 h = Src.SampleLevel(Samp, input.uv + float2(0.0, t.y), 0.0).rgb;

    float bL = luma2(b), dL = luma2(d), eL = luma2(e), fL = luma2(f), hL = luma2(h);
    float nz = 0.25 * (bL + dL + fL + hL) - eL;
    float range = max(max(max(bL, dL), max(eL, fL)), hL) - min(min(min(bL, dL), min(eL, fL)), hL);
    nz = clamp(abs(nz) / max(range, 1e-5), 0.0, 1.0);
    nz = 1.0 - 0.5 * nz;

    float3 mn4 = min(min(b, d), min(f, h));
    float3 mx4 = max(max(b, d), max(f, h));
    float3 hitMin = min(mn4, e) / max(4.0 * mx4, float3(1e-5));
    float3 hitMax = (float3(1.0) - max(mx4, e)) / min(4.0 * mn4 - float3(4.0), float3(-1e-5));

    hitMin = select(mx4 == 0.0, float3(RCAS_NO_BOUND), hitMin);
    hitMax = select(mn4 == 1.0, float3(-RCAS_NO_BOUND), hitMax);
    float3 lobeRgb = max(-hitMin, hitMax);
    float lobe = max(-RCAS_LIMIT, min(max(lobeRgb.r, max(lobeRgb.g, lobeRgb.b)), 0.0)) * Sharpen.Params.z;
    lobe *= nz;
    float3 c = (lobe * (b + d + f + h) + e) / (4.0 * lobe + 1.0);
    return float4(clamp(c, 0.0, 1.0), centre.a);
}
