import khaoz.fullscreen;

struct BlurParams
{
    float4 Texel;
    float4 Params;
    float4 Weights[9];
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<BlurParams> Blur;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float2 uv = input.uv;
    float2 uvDx = ddx(uv);
    float2 uvDy = ddy(uv);
    int radius = int(Blur.Params.x);
    float2 dir = Blur.Params.yz * Blur.Texel.xy;
    float3 sum = Src.SampleGrad(Samp, uv, uvDx, uvDy).rgb * Blur.Weights[0].x;
    for (int i = 1; i <= radius; i++)
    {
        float weight = Blur.Weights[i].x;
        float2 offset = dir * float(i);
        sum += Src.SampleGrad(Samp, uv + offset, uvDx, uvDy).rgb * weight;
        sum += Src.SampleGrad(Samp, uv - offset, uvDx, uvDy).rgb * weight;
    }
    return float4(sum, 1.0);
}
