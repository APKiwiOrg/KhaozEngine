module "khaoz.ground";

import khaoz.atmosphere;
import khaoz.lighting;
import khaoz.litpacking;
import khaoz.material;
import khaoz.shadowvisibility;
import khaoz.watervolumes;

public struct GroundVertex
{
    [[vk::location(0)]] public float3 position : TEXCOORD0;
    [[vk::location(1)]] public float3 normal : TEXCOORD1;
    [[vk::location(2)]] public float4 weights : TEXCOORD2;
    [[vk::location(3)]] public float2 uv : TEXCOORD3;
    [[vk::location(4)]] public float4 tangent : TEXCOORD4;
    [[vk::location(5)]] public float4 model0 : TEXCOORD5;
    [[vk::location(6)]] public float4 model1 : TEXCOORD6;
    [[vk::location(7)]] public float4 model2 : TEXCOORD7;
    [[vk::location(8)]] public float4 model3 : TEXCOORD8;
    [[vk::location(9)]] public float4 tint : TEXCOORD9;
    [[vk::location(10)]] public float4 emissive : TEXCOORD10;
};

public struct GroundProjection
{
    public float3 absolutePosition;
    public float3 dx;
    public float3 dy;
};

public GroundProjection groundProjection(LitFrame frame, float3 worldPos)
{
    // Take derivatives before the material branches diverge, then scale for the temporal mip bias.
    float scale = materialGradScale(frame);
    GroundProjection projection;
    projection.dx = ddx(worldPos) * scale;
    projection.dy = ddy(worldPos) * scale;
    projection.absolutePosition = worldPos + frame.RenderOrigin.xyz;
    return projection;
}

public float3 triplanarWeights(float3 normal, float sharpness)
{
    float3 weights = pow(abs(normal), float3(sharpness));
    return weights / max(weights.x + weights.y + weights.z, 1e-5);
}

public float3 lightGround(LitFrame frame, AtmosphereParameters atmo, float3 worldPos, float2 pixel,
    float3 geometricNormal, float3 normal, float3 albedo, float3 emissive, float specStrength, float specExp,
    ByteAddressBuffer pointLights, ByteAddressBuffer clusters, ByteAddressBuffer waterVolumes,
    Texture2D<float4> causticMap, SamplerState causticSampler, Texture2D<float4> shadowAtlas,
    Texture2D<float4> pointAtlas, Texture2D<float4> transientAtlas, SamplerState shadowSampler,
    Texture2D<float4> skyView, SamplerState skySampler, out float visibility, out float3 ambient,
    bool geometricShadowBias = false)
{
    uint clusterIndex = 0u;
    bool clusterValid = false;
    if (frame.ClusterCamera.w > 0.0 || frame.Params.y >= 1.0)
        clusterValid = clusterForFragment(frame, worldPos, clusterIndex);
    UnderwaterKey underwater = underwaterKeyForFragment(frame, waterVolumes, causticMap, causticSampler,
        worldPos, clusterValid, clusterIndex);
    float ndl = max(dot(geometricShadowBias ? geometricNormal : normal, -normalize(frame.LightDir.xyz)), 0.0);
    visibility = sampleKeyShadow(frame, shadowAtlas, shadowSampler, underwater, worldPos, geometricNormal, ndl, pixel);

    float3 diffuse, specular;
    computeLighting(frame, underwater, clusterValid, clusterIndex, pointLights, clusters,
        pointAtlas, transientAtlas, shadowSampler, normal, worldPos, specStrength, specExp, visibility, diffuse, specular);
    float3 indirect = indirectDiffuse(frame, normal);
    float3 lit = albedo * (indirect + diffuse) + specular + emissive;
    float3 transmission;
    lit = atmosphereFogKeyShadowed(frame, atmo, skyView, skySampler, shadowAtlas, shadowSampler,
        lit, worldPos, frame.RenderOrigin.w > 0.5, transmission);
    ambient = albedo * indirect * transmission;
    return lit;
}
