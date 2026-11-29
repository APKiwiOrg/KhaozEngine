import khaoz.fullscreen;

struct BrightParams
{
    float4 Params;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<BrightParams> Bright;

float luma(float3 color) { return dot(color, float3(0.299, 0.587, 0.114)); }

float kneeWeight(float l, float threshold, float knee)
{
    if (knee <= 0.0) return l >= threshold ? 1.0 : 0.0;
    float lo = threshold - knee;
    float hi = threshold + knee;
    float t = clamp((l - lo) / max(hi - lo, 1e-5), 0.0, 1.0);
    return t * t * (3.0 - 2.0 * t);
}

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float3 color = Src.Sample(Samp, input.uv).rgb;
    float weight = kneeWeight(luma(color), Bright.Params.x, Bright.Params.y);
    return float4(color * weight, 1.0);
}
