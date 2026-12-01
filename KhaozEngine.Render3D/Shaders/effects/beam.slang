import khaoz.atmosphere;
#include "model-preserve.slang"

struct BeamParameters
{
    float4x4 ViewProj;
    float4 Time;
};

[[vk::binding(0, 0)]] ConstantBuffer<BeamParameters> U;
[[vk::binding(1, 0)]] ConstantBuffer<AtmosphereParameters> Atmosphere;
[[vk::binding(2, 0)]] Texture2D<float4> AtmoSkyView;
[[vk::binding(3, 0)]] SamplerState AtmoSkySampler;

struct BeamVertex
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(1)]] float2 Uv : TEXCOORD1;
    [[vk::location(2)]] float4 CoreColor : TEXCOORD2;
    [[vk::location(3)]] float4 GlowColor : TEXCOORD3;
    [[vk::location(4)]] float4 Shape : TEXCOORD4;
    [[vk::location(5)]] float4 Anim : TEXCOORD5;
};

struct BeamVaryings
{
    [[vk::location(0)]] float2 vUv : TEXCOORD0;
    [[vk::location(1)]] float4 vCoreColor : TEXCOORD1;
    [[vk::location(2)]] float4 vGlowColor : TEXCOORD2;
    [[vk::location(3)]] float4 vShape : TEXCOORD3;
    [[vk::location(4)]] float4 vAnim : TEXCOORD4;
    [[vk::location(5)]] float3 vWorld : TEXCOORD5;
    float4 position : SV_Position;
};

[shader("vertex")]
BeamVaryings vertexMain(BeamVertex input)
{
    return { input.Uv, input.CoreColor, input.GlowColor, input.Shape, input.Anim,
        input.Position, mul(U.ViewProj, float4(input.Position, 1.0)) };
}

[shader("fragment")]
PreservedModelOutputs fragmentMain(BeamVaryings input)
{
    float coreFrac = max(input.vShape.x, 0.02);
    float glowSoft = max(input.vShape.y, 0.5);
    float taper = clamp(input.vShape.z, 0.0, 0.5);
    float distance = abs(input.vUv.x * 2.0 - 1.0);
    float core = 1.0 - smoothstep(coreFrac * 0.6, coreFrac, distance);
    float glow = pow(max(1.0 - distance, 0.0), glowSoft);
    float taperFade = taper > 0.0
        ? smoothstep(0.0, taper, input.vUv.y) * smoothstep(0.0, taper, 1.0 - input.vUv.y)
        : 1.0;
    float pulse = 1.0 + input.vAnim.y * sin(U.Time.x * input.vAnim.x);
    float flow = input.vAnim.z != 0.0
        ? 0.85 + 0.15 * sin((input.vUv.y - U.Time.x * input.vAnim.z) * 6.2831853)
        : 1.0;
    float alpha = max(taperFade * pulse, 0.0);
    float3 rgb = input.vCoreColor.rgb * input.vCoreColor.a * core * flow
        + input.vGlowColor.rgb * input.vGlowColor.a * glow;
    float3 transmission;
    rgb = shadeAtmosphereFog(Atmosphere, AtmoSkyView, AtmoSkySampler, rgb, input.vWorld,
        U.Time.w > 0.5, U.Time.z > 0.5, transmission);
    return preserveModelOutputs(float4(rgb, alpha));
}
