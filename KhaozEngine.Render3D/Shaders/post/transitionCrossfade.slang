import khaoz.fullscreen;

struct CrossfadeParams
{
    float4 P;
};

struct FragmentInput
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<CrossfadeParams> Params;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    // Match the final blit's flip for a raw ColorTex copy.
    float2 uv = float2(input.uv.x, 1.0 - input.uv.y);
    return float4(Src.Sample(Samp, uv).rgb, Params.P.x);
}
