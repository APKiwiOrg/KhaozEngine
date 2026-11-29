import khaoz.atmosphere;
import khaoz.billboard;
#include "model-preserve.slang"

[[vk::binding(0, 0)]] ConstantBuffer<FogBlendParameters> U;
[[vk::binding(1, 0)]] Texture2D<float4> Tex;
[[vk::binding(2, 0)]] SamplerState Samp;
[[vk::binding(3, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(4, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(5, 0)]] SamplerState AtmoSkySampler;

[shader("vertex")]
BillboardVaryings vertexMain(BillboardVertex input)
{
    return billboardVertex(input, U.ViewProj);
}

[shader("fragment")]
PreservedModelOutputs fragmentMain(BillboardVaryings input)
{
    float4 tinted = Tex.Sample(Samp, input.vUv) * input.vColor;
    float3 transmission;
    float3 rgb = shadeAtmosphereFog(Atmosphere, AtmoSkyView, AtmoSkySampler, tinted.rgb, input.vWorld,
        U.FogBlend.x > 0.5, U.FogBlend.y > 0.5, transmission);
    return preserveModelOutputs(float4(rgb, tinted.a));
}
