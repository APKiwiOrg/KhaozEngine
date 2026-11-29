import khaoz.atmosphere;
import khaoz.interiorcut;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.material;
import khaoz.shadowvisibility;

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> U;
[[vk::binding(1, 0)]] StructuredBuffer<PointLightRecord> PointLights;
[[vk::binding(2, 0)]] StructuredBuffer<uint4> PointLightClusters;
[[vk::binding(3, 0)]] Texture2D<float4> Albedo;
[[vk::binding(4, 0)]] Texture2D<float4> NormalMap;
[[vk::binding(5, 0)]] Texture2D<float4> RoughnessMap;
[[vk::binding(6, 0)]] SamplerState Samp;
[[vk::binding(7, 0)]] Texture2D<float4> ShadowMap;
[[vk::binding(8, 0)]] SamplerState ShadowSamp;
[[vk::binding(9, 0)]] Texture2D<float4> PointShadowMap;
[[vk::binding(10, 0)]] Texture2D<float4> PointShadowTransientMap;
[[vk::binding(11, 0)]] ConstantBuffer<AtmosphereParameters> Atmo;
[[vk::binding(12, 0)]] Texture2D<float4> SkyView;
[[vk::binding(13, 0)]] SamplerState SkySampler;
[[vk::binding(14, 0)]] Texture2D<float4> InteriorCut;
[[vk::binding(15, 0)]] StructuredBuffer<uint4> WaterVolumes;
[[vk::binding(16, 0)]] Texture2D<float4> CausticMap;
[[vk::binding(17, 0)]] SamplerState CausticSampler;
[[vk::binding(18, 0)]] SamplerState NormalSamp;
[[vk::binding(19, 0)]] SamplerState RoughnessSamp;
[[vk::binding(20, 0)]] Texture2D<float4> EmissiveMap;
[[vk::binding(21, 0)]] SamplerState EmissiveSamp;
[[vk::binding(22, 0)]] ConstantBuffer<LitMaterialParameters> MaterialParams;

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 colour : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
    [[vk::location(4)]] float4 tangent : TEXCOORD4;
    [[vk::location(5)]] float4 model0 : TEXCOORD5;
    [[vk::location(6)]] float4 model1 : TEXCOORD6;
    [[vk::location(7)]] float4 model2 : TEXCOORD7;
    [[vk::location(8)]] float4 model3 : TEXCOORD8;
    [[vk::location(9)]] float4 tint : TEXCOORD9;
    [[vk::location(10)]] float4 emissive : TEXCOORD10;
    [[vk::location(11)]] float4 specParams : TEXCOORD11;
    [[vk::location(12)]] float dynamicMask : TEXCOORD12;
    [[vk::location(13)]] float2 dissolve : TEXCOORD13;
    [[vk::location(14)]] float dissolveComplement : TEXCOORD14;
};

struct ModelVaryings
{
    [[vk::location(0)]] float3 normal : TEXCOORD0;
    [[vk::location(1)]] float4 colour : TEXCOORD1;
    [[vk::location(2)]] float3 worldPos : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
    [[vk::location(4)]] float4 tint : TEXCOORD4;
    [[vk::location(5)]] float4 emissive : TEXCOORD5;
    [[vk::location(6)]] float4 specParams : TEXCOORD6;
    [[vk::location(7)]] float4 tangent : TEXCOORD7;
    [[vk::location(8)]] float dynamicMask : TEXCOORD8;
    [[vk::location(9)]] float2 dissolve : TEXCOORD9;
    [[vk::location(10)]] float dissolveComplement : TEXCOORD10;
    float4 position : SV_Position;
};

struct ModelTargets
{
    float4 colour : SV_Target0;
    float4 normal : SV_Target1;
    float4 depth : SV_Target2;
};

[shader("vertex")]
ModelVaryings vertexMain(VertexInput input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 world = mul(model, float4(input.position, 1.0));
    float3 localNormal = input.normal;
    float4 localTangent = input.tangent;

    ModelVaryings output;
    output.position = mul(U.ViewProj, world);
    output.normal = normalize(mul((float3x3)model, localNormal));
    output.colour = input.colour;
    output.worldPos = world.xyz;
    output.uv = input.uv;
    output.tangent = float4(mul((float3x3)model, localTangent.xyz), localTangent.w);
    output.tint = input.tint;
    output.emissive = input.emissive;
    output.specParams = input.specParams;
    output.dynamicMask = input.dynamicMask;
    output.dissolve = input.dissolve;
    output.dissolveComplement = input.dissolveComplement;
    return output;
}

float dhash(float3 p)
{
    return frac(sin(dot(p, float3(12.9898, 78.233, 37.719))) * 43758.5453);
}
float dnoise(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = dhash(i + float3(0, 0, 0)), n100 = dhash(i + float3(1, 0, 0));
    float n010 = dhash(i + float3(0, 1, 0)), n110 = dhash(i + float3(1, 1, 0));
    float n001 = dhash(i + float3(0, 0, 1)), n101 = dhash(i + float3(1, 0, 1));
    float n011 = dhash(i + float3(0, 1, 1)), n111 = dhash(i + float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
               lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
}

[shader("fragment")]
ModelTargets fragmentMain(ModelVaryings input)
{
    float3 normal = normalize(input.normal);
    LitMaterialSample material = sampleLitMaterial(input.uv, materialGradScale(U), Albedo, Samp, NormalMap,
        NormalSamp, RoughnessMap, RoughnessSamp, EmissiveMap, EmissiveSamp);
    if (input.specParams.z > 0.0 && material.albedo.a < input.specParams.z) discard;
    if (input.specParams.w > 0.5 && interiorCut(InteriorCut, U.InteriorCutWindow, U.InteriorCutHeights, input.worldPos))
        discard;

    LitSurface surface = lightModelSurface(U, material, input.worldPos, input.position.xy, normal, input.tangent,
        input.colour.rgb, input.tint.rgb, input.specParams, PointLights, PointLightClusters, WaterVolumes,
        CausticMap, CausticSampler, ShadowMap, PointShadowMap, PointShadowTransientMap, ShadowSamp);
    float3 lit = surface.lit;
    if (input.dissolve.x > 0.0 || input.dissolveComplement > 0.5)
    {
        float threshold = clamp(input.dissolve.x, 0.0, 1.0);
        float edgeWidth = max(input.dissolve.y, 1e-3);
        float mask = dnoise((input.worldPos + U.RenderOrigin.xyz) * 6.0);
        bool keep = input.dissolveComplement > 0.5 ? mask < threshold : mask >= threshold;
        if (!keep) discard;
        lit += input.emissive.rgb * (1.0 - smoothstep(threshold, threshold + edgeWidth, mask));
    }
    else
        lit += input.emissive.rgb;
    lit += material.emissive * MaterialParams.MaterialEmissive.rgb;
    float3 transmission;
    lit = atmosphereFogKeyShadowed(U, Atmo, SkyView, SkySampler, ShadowMap, ShadowSamp,
        lit, input.worldPos, U.RenderOrigin.w > 0.5, transmission);

    ModelTargets output;
    output.colour = float4(lit, 1.0);
    output.normal = float4(normal * 0.5 + 0.5, 1.0 - clamp(input.dynamicMask, 0.0, 1.0));
    output.depth = float4(input.position.zzz, 1.0);
    return output;
}
