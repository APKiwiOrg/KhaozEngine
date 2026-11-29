import khaoz.fullscreen;

struct ApplyParams
{
    float4 Params;
};

[[vk::binding(0, 0)]] Texture2D<float4> Src;
[[vk::binding(1, 0)]] Texture2D<float4> OffsetTex;
[[vk::binding(2, 0)]] SamplerState Samp;
[[vk::binding(3, 0)]] ConstantBuffer<ApplyParams> Apply;

[shader("vertex")]
FullscreenVaryings vertexMain(uint vertexId : SV_VertexID) { return fullscreenTriangle(vertexId); }

[shader("fragment")]
float4 fragmentMain(FullscreenVaryings input) : SV_Target0
{
    float2 uv = input.uv;
    float4 own = Src.Sample(Samp, uv);
    float2 offset = OffsetTex.Sample(Samp, uv).rg;
    float2 duv = clamp(offset * Apply.Params.x, -Apply.Params.y, Apply.Params.y);
    uint width, height;
    Src.GetDimensions(width, height);
    float2 halfTexel = 0.5 / float2(width, height);
    float2 warpedUv = clamp(uv + duv, halfTexel, 1.0 - halfTexel);
    float3 warped = Src.Sample(Samp, warpedUv).rgb;
    // Keep the unwarped alpha so distortion preserves the transparent background marker.
    return float4(warped, own.a);
}
