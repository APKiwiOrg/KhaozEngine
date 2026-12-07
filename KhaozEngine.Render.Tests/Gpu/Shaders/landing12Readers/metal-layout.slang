#if defined(KHAOZ_METAL_DEAD_STRIPPED)
[[vk::binding(0, 0)]] Texture2D<float4> A;
[[vk::binding(1, 0)]] Texture2D<float4> NeverRead;
[[vk::binding(2, 0)]] Texture2D<float4> B;
[[vk::binding(3, 0)]] SamplerState S;
#elif defined(KHAOZ_METAL_STORAGE)
[[vk::binding(0, 0)]] ByteAddressBuffer Values;
[[vk::binding(1, 0)]] Texture2D<float4> T;
[[vk::binding(2, 0)]] SamplerState S;
#else
struct TintBlock { float4 Tint; };
[[vk::binding(0, 0)]] Texture2D<float4> T;
[[vk::binding(1, 0)]] SamplerState S;
[[vk::binding(2, 0)]] ConstantBuffer<TintBlock> Block;
#endif

[shader("vertex")]
float4 vertexMain([[vk::location(0)]] float3 position : TEXCOORD0) : SV_Position
{
    return float4(position, 1.0);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    float2 uv = float2(0.5);
#if defined(KHAOZ_METAL_DEAD_STRIPPED)
    return A.Sample(S, uv) + B.Sample(S, uv);
#elif defined(KHAOZ_METAL_STORAGE)
    return asfloat(Values.Load4(0u)) + T.Sample(S, uv);
#else
    return T.Sample(S, uv) * Block.Tint;
#endif
}
