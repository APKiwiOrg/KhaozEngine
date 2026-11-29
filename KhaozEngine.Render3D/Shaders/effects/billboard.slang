import khaoz.atmosphere;
import khaoz.billboard;
import khaoz.tonemap;

[[vk::binding(0, 0)]] ConstantBuffer<FogBlendParameters> U;
[[vk::binding(1, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(2, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(3, 0)]] SamplerState AtmoSkySampler;

[shader("vertex")]
BillboardVaryings vertexMain(BillboardVertex input)
{
    return billboardVertex(input, U.ViewProj);
}

float3 shadeDisplayFog(float3 rgb, float3 fragmentRelative)
{
    if (U.FogBlend.y <= 0.5) return rgb;
    float3 transmission = atmosphereTransmittance(Atmosphere, fragmentRelative);
    if (U.FogBlend.x > 0.5) return rgb * transmission;
    if (all(transmission == float3(1.0))) return rgb;
    float3 haze = atmosphereFogColour(Atmosphere, AtmoSkyView, AtmoSkySampler, fragmentRelative);
    float3 displayHaze = Atmosphere.Tone.x > 0.5 ? tonemapColour(haze, Atmosphere.Tone.yzw) : saturate(haze);
    return rgb * transmission + displayHaze * (float3(1.0) - transmission);
}

[shader("fragment")]
float4 fragmentMain(BillboardVaryings input) : SV_Target0
{
    float distance = length(input.vUv * 2.0 - 1.0);
    float alpha = 1.0 - smoothstep(0.55, 1.0, distance);
    return float4(shadeDisplayFog(input.vColor.rgb, input.vWorld), input.vColor.a * alpha);
}
