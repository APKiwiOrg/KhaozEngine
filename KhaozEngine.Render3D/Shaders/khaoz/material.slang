module "khaoz.material";

import khaoz.litpacking;
import khaoz.lighting;
import khaoz.shadowvisibility;
import khaoz.watervolumes;

public struct LitMaterialSample
{
    public float4 albedo;
    public float3 normal;
    public float roughness;
    public float3 emissive;
};

public struct LitSurface
{
    public float3 lit;
    public float3 indirectDiffuse;
    public float keyVisibility;
};

public float materialGradScale(LitFrame frame)
{
    return 1.0 + frame.Params.w;
}

public float4 materialSample(Texture2D<float4> map, SamplerState samplerState, float2 uv, float gradientScale)
{
    return map.SampleGrad(samplerState, uv, ddx(uv) * gradientScale, ddy(uv) * gradientScale);
}

public LitMaterialSample sampleLitMaterial(float2 uv, float gradientScale,
    Texture2D<float4> albedo, SamplerState albedoSampler, Texture2D<float4> normal, SamplerState normalSampler,
    Texture2D<float4> roughness, SamplerState roughnessSampler, Texture2D<float4> emissive, SamplerState emissiveSampler)
{
    LitMaterialSample material;
    material.albedo = materialSample(albedo, albedoSampler, uv, gradientScale);
    material.normal = materialSample(normal, normalSampler, uv, gradientScale).xyz;
    material.roughness = materialSample(roughness, roughnessSampler, uv, gradientScale).g;
    material.emissive = materialSample(emissive, emissiveSampler, uv, gradientScale).rgb;
    return material;
}

public LitSurface lightModelSurface(LitFrame frame, LitMaterialSample material, float3 worldPos, float2 pixel,
    float3 geometricNormal, float4 tangent, float3 vertexColour, float3 tint, float4 specParams,
    StructuredBuffer<PointLightRecord> pointLights, StructuredBuffer<uint4> pointLightClusters,
    StructuredBuffer<uint4> waterVolumes, Texture2D<float4> causticMap, SamplerState causticSampler,
    Texture2D<float4> shadowAtlas, Texture2D<float4> pointAtlas, Texture2D<float4> transientAtlas, SamplerState shadowSampler)
{
    float3 normal = geometricNormal;
    if (dot(tangent.xyz, tangent.xyz) > 1e-10)
    {
        float3 T = normalize(tangent.xyz);
        T = normalize(T - geometricNormal * dot(geometricNormal, T));
        float3 B = cross(geometricNormal, T) * tangent.w;
        normal = normalize(mul(material.normal * 2.0 - 1.0, float3x3(T, B, geometricNormal)));
    }

    float3 albedo = vertexColour * tint * material.albedo.rgb;
    float specStrength = specParams.x * (1.0 - material.roughness);
    float specExp = max(lerp(specParams.y, 8.0, material.roughness), 1.0);
    float ndl = max(dot(normal, -normalize(frame.LightDir.xyz)), 0.0);
    uint clusterIndex = 0u;
    bool clusterValid = false;
    if (frame.ClusterCamera.w > 0.0 || frame.Params.y >= 1.0)
        clusterValid = clusterForFragment(frame, worldPos, clusterIndex);
    UnderwaterKey underwater = underwaterKeyForFragment(frame, waterVolumes, causticMap, causticSampler,
        worldPos, clusterValid, clusterIndex);
    float keyVisibility = sampleKeyShadow(frame, shadowAtlas, shadowSampler, underwater, worldPos,
        geometricNormal, ndl, pixel);

    float3 diffuse, specular;
    computeLighting(frame, underwater, clusterValid, clusterIndex, pointLights, pointLightClusters,
        pointAtlas, transientAtlas, shadowSampler, normal, worldPos, specStrength, specExp,
        keyVisibility, diffuse, specular);
    float3 indirect = indirectDiffuse(frame, normal);
    LitSurface surface;
    surface.lit = albedo * (indirect + diffuse) + specular;
    surface.indirectDiffuse = albedo * indirect;
    surface.keyVisibility = keyVisibility;
    return surface;
}
