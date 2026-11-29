import khaoz.fullscreen;

struct FinalParams
{
    float4 Params;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] SamplerState Samp;
[[vk::binding(2, 0)]] ConstantBuffer<FinalParams> Final;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    // The chain supplies Params.y because each fullscreen pass flips vertically.
    float2 suv = Final.Params.y > 0.5 ? float2(input.uv.x, 1.0 - input.uv.y) : input.uv;
    float4 s = Src.Sample(Samp, suv);
    // Offscreen previews retain the scene's alpha marker so the cleared background composites transparently.
    float outA = Final.Params.x > 0.5 ? s.a : 1.0;
    return float4(s.rgb, outA);
}
