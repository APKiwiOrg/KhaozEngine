import khaoz.atmosphere;
import khaoz.billboard;
#include "model-preserve.slang"

[[vk::binding(0, 0)]] ConstantBuffer<FogBlendParameters> U;
[[vk::binding(1, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(2, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(3, 0)]] SamplerState AtmoSkySampler;

struct TrailVertex
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(1)]] float3 Uv : TEXCOORD1;
    [[vk::location(2)]] float4 Color : TEXCOORD2;
};

struct TrailVaryings
{
    [[vk::location(0)]] float3 vUv : TEXCOORD0;
    [[vk::location(1)]] float4 vColor : TEXCOORD1;
    [[vk::location(2)]] float3 vWorld : TEXCOORD2;
    float4 position : SV_Position;
};

[shader("vertex")]
TrailVaryings vertexMain(TrailVertex input)
{
    return { input.Uv, input.Color, input.Position, mul(U.ViewProj, float4(input.Position, 1.0)) };
}

[shader("fragment")]
PreservedModelOutputs fragmentMain(TrailVaryings input)
{
    float distance = abs(input.vUv.x * 2.0 - 1.0);
    float softness = saturate(input.vUv.z);
    float edge = 1.0 - smoothstep(1.0 - softness, 1.0, distance);
    float3 transmission;
    float3 rgb = shadeAtmosphereFog(Atmosphere, AtmoSkyView, AtmoSkySampler, input.vColor.rgb,
        input.vWorld, U.FogBlend.x > 0.5, U.FogBlend.y > 0.5, transmission);
    return preserveModelOutputs(float4(rgb, input.vColor.a * edge));
}
