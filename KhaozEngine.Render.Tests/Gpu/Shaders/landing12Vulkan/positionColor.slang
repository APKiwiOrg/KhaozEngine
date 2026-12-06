#ifndef FRAGMENT_COLOR
#define FRAGMENT_COLOR 1.0
#endif

#if defined(VERTEX_UNIFORM)
struct Uniform
{
    float4 value;
};

[[vk::binding(0, 0)]] ConstantBuffer<Uniform> U;
#if defined(EXTRA_VERTEX_UNIFORMS)
[[vk::binding(0, 1)]] ConstantBuffer<Uniform> U1;
[[vk::binding(0, 2)]] ConstantBuffer<Uniform> U2;
#endif
#endif

#if defined(FRAGMENT_TEXTURE_SAMPLER)
[[vk::binding(0, 0)]] Texture2D<float4> Tex;
[[vk::binding(1, 0)]] SamplerState Samp;
#endif

[shader("vertex")]
float4 vertexMain([[vk::location(0)]] float3 position : TEXCOORD0) : SV_Position
{
    return float4(position, 1.0);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return float4(FRAGMENT_COLOR);
}
