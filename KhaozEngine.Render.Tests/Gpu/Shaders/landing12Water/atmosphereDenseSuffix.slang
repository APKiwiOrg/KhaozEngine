struct PrefixParameters
{
    float4 value;
};

struct AtmosphereParameters
{
    float4 Planet;
    float4 Rayleigh;
    float4 Mie;
    float4 Ozone;
    float4 GroundHaze;
    float4 Sun;
    float4 Moon;
    float4 Tint;
    float4 Floors;
    float4 Camera;
    float4 Origin;
    float4 SunT;
    float4 MoonT;
    float4 Right;
    float4 Up;
    float4 Back;
    float4 Ray;
    float4 Res;
    float4 Tone;
    float4 NightTint;
    float4 FogScatter;
    float4 FogSource;
    float4 FogHorizon;
    float4 FogShadow;
};

[[vk::binding(0, 0)]] ConstantBuffer<PrefixParameters> Prefix0;
[[vk::binding(1, 0)]] ConstantBuffer<PrefixParameters> Prefix1;
[[vk::binding(2, 0)]] ConstantBuffer<PrefixParameters> Prefix2;
#if PREFIX_COUNT >= 4
[[vk::binding(3, 0)]] ConstantBuffer<PrefixParameters> Prefix3;
#endif
#if PREFIX_COUNT >= 7
[[vk::binding(4, 0)]] ConstantBuffer<PrefixParameters> Prefix4;
[[vk::binding(5, 0)]] ConstantBuffer<PrefixParameters> Prefix5;
[[vk::binding(6, 0)]] ConstantBuffer<PrefixParameters> Prefix6;
#endif
#if PREFIX_COUNT == 11
[[vk::binding(7, 0)]] ConstantBuffer<PrefixParameters> Prefix7;
[[vk::binding(8, 0)]] ConstantBuffer<PrefixParameters> Prefix8;
[[vk::binding(9, 0)]] ConstantBuffer<PrefixParameters> Prefix9;
[[vk::binding(10, 0)]] ConstantBuffer<PrefixParameters> Prefix10;
#endif

#if PREFIX_COUNT == 3
[[vk::binding(3, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(4, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(5, 0)]] SamplerState AtmoSkySampler;
#elif PREFIX_COUNT == 4
[[vk::binding(4, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(5, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(6, 0)]] SamplerState AtmoSkySampler;
#elif PREFIX_COUNT == 7
[[vk::binding(7, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(8, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(9, 0)]] SamplerState AtmoSkySampler;
#elif PREFIX_COUNT == 11
[[vk::binding(11, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(12, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(13, 0)]] SamplerState AtmoSkySampler;
#endif

struct Varyings
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
Varyings vertexMain(uint index : SV_VertexID)
{
    Varyings output;
    output.uv = float2((index << 1u) & 2u, index & 2u);
    output.position = float4(output.uv * 2.0 - 1.0, 0.0, 1.0);
    return output;
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
{
    float4 prefix = Prefix0.value + Prefix1.value + Prefix2.value;
#if PREFIX_COUNT >= 4
    prefix = prefix + Prefix3.value;
#endif
#if PREFIX_COUNT >= 7
    prefix = prefix + Prefix4.value + Prefix5.value + Prefix6.value;
#endif
#if PREFIX_COUNT == 11
    prefix = prefix + Prefix7.value + Prefix8.value + Prefix9.value + Prefix10.value;
#endif
    return AtmoSkyView.Sample(AtmoSkySampler, uv) * Atmosphere.Tint.w + prefix;
}
