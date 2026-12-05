// These reader fixtures intentionally require the SPIR-V ImageQuery capability.
#pragma warning(disable : 41012)

[[vk::binding(0, 0)]] Texture2D<float4> Tex;
[[vk::binding(1, 0)]] SamplerState Samp;

[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float2 uv = position.xy / 64.0;
#if defined(BEFORE_KILL)
    float lod = Tex.CalculateLevelOfDetailUnclamped(Samp, uv);
#endif
    if (uv.x < 0.5) discard;
#if !defined(BEFORE_KILL)
    float lod = Tex.CalculateLevelOfDetailUnclamped(Samp, uv);
#endif
    return lod;
}
