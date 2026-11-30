module "khaoz.watervolumes";

import khaoz.litpacking;

public bool clusterForFragment(LitFrame frame, float3 worldPos, out uint clusterIndex)
{
    clusterIndex = 0u;
    if (frame.ClusterDepth.w < -0.5) return false;

    float4 clip = mul(frame.ViewProj, float4(worldPos, 1.0));
    if (any(isnan(clip)) || any(isinf(clip)) || clip.w <= 0.0) return false;
    float2 ndc = clip.xy / clip.w;
    if (any(isnan(ndc)) || any(isinf(ndc))) return false;
    const float ndcEpsilon = 1e-5;
    if (ndc.x < -1.0 - ndcEpsilon || ndc.x > 1.0 + ndcEpsilon ||
        ndc.y < -1.0 - ndcEpsilon || ndc.y > 1.0 + ndcEpsilon) return false;

    float depth = dot(worldPos - frame.CameraPos.xyz, frame.ClusterCamera.xyz);
    if (isnan(depth) || isinf(depth)) return false;
    float depthEpsilon = 1e-4 * max(1.0, max(abs(frame.ClusterDepth.x), abs(frame.ClusterDepth.y)));
    if (depth < frame.ClusterDepth.x - depthEpsilon || depth > frame.ClusterDepth.y + depthEpsilon) return false;
    float clampedDepth = clamp(depth, frame.ClusterDepth.x, frame.ClusterDepth.y);

    float zNorm;
    if (frame.ClusterDepth.w > 0.5) {
        if (frame.ClusterDepth.x <= 0.0 || frame.ClusterDepth.z <= 0.0) return false;
        zNorm = log(max(clampedDepth, frame.ClusterDepth.x) / frame.ClusterDepth.x) / frame.ClusterDepth.z;
    } else {
        float span = frame.ClusterDepth.y - frame.ClusterDepth.x;
        if (span <= 0.0) return false;
        zNorm = (clampedDepth - frame.ClusterDepth.x) / span;
    }
    if (isnan(zNorm) || isinf(zNorm)) return false;

    int tileX = clamp(int(floor((ndc.x * 0.5 + 0.5) * 16.0)), 0, 15);
    int tileY = clamp(int(floor((ndc.y * 0.5 + 0.5) * 9.0)), 0, 8);
    int tileZ = clamp(int(floor(clamp(zNorm, 0.0, 1.0) * 24.0)), 0, 23);
    clusterIndex = uint((tileZ * 9 + tileY) * 16 + tileX);
    return true;
}

public struct UnderwaterKey
{
    public bool submerged;
    public float depth;
    public float3 entry;
    public float pathLength;
    public float3 transmittance;
    public float penumbraPerMetre;
};

public struct WaterVolumeData
{
    public float4 bounds;
    public float4 level;
    public float4 optics;
};

uint waterVolumeRecordStart(uint record)
{
    return 28512u + record * 3u;
}

float4 readWaterVolumeVector(ByteAddressBuffer volumes, uint index)
{
    return asfloat(volumes.Load4(index * 16u));
}

public WaterVolumeData readWaterVolume(ByteAddressBuffer volumes, uint record)
{
    uint baseVector = waterVolumeRecordStart(record);
    WaterVolumeData volume;
    volume.bounds = readWaterVolumeVector(volumes, baseVector);
    volume.level = readWaterVolumeVector(volumes, baseVector + 1u);
    volume.optics = readWaterVolumeVector(volumes, baseVector + 2u);
    return volume;
}

uint waterVolumeWord(ByteAddressBuffer volumes, uint word)
{
    return pickPackedLane(volumes.Load4((word >> 2u) * 16u), word & 3u);
}

float underwaterCausticTerm(ByteAddressBuffer volumes, Texture2D<float4> causticMap,
    SamplerState causticSampler, UnderwaterKey key, float layer, float D) {
    float4 window = readWaterVolumeVector(volumes, 40800u);
    float2 uv = (key.entry.xz - window.xy) * window.z;
    float2 edge = min(uv, float2(1.0) - uv) * (1.0 / window.z);
    float fade = smoothstep(0.0, 4.0, min(edge.x, edge.y));
    if (fade <= 0.0) return 1.0;
    float2 atlas = float2((layer - 1.0 + clamp(uv.x, 0.0, 1.0)) / window.w, clamp(uv.y, 0.0, 1.0));
    float4 slices = causticMap.SampleLevel(causticSampler, atlas, 0.0);
    float x = key.depth / D;
    float term = x <= 0.125 ? lerp(1.0, slices.r, x / 0.125)
        : x <= 0.25 ? lerp(slices.r, slices.g, (x - 0.125) / 0.125)
        : x <= 0.5 ? lerp(slices.g, slices.b, (x - 0.25) / 0.25)
        : x <= 1.0 ? lerp(slices.b, slices.a, (x - 0.5) / 0.5) : slices.a;
    float blur = key.pathLength * key.penumbraPerMetre / 0.25;
    return max(0.0, lerp(1.0, term, fade / (1.0 + blur * blur)));
}

public UnderwaterKey underwaterKeyForFragment(LitFrame frame, ByteAddressBuffer volumes,
    Texture2D<float4> causticMap, SamplerState causticSampler, float3 renderPos, bool clusterValid, uint clusterIndex) {
    UnderwaterKey result;
    result.submerged = false;
    result.depth = 0.0;
    result.entry = renderPos;
    result.pathLength = 0.0;
    result.transmittance = float3(1.0);
    result.penumbraPerMetre = 0.0;

    uint recordCount = uint(frame.ClusterCamera.w);
    if (recordCount == 0u) return result;

    uint header = clusterValid ? waterVolumeWord(volumes, clusterIndex) : 255u;
    bool fullScan = header > 32u;
    uint candidateCount = fullScan ? recordCount : header;
    float surfaceY = 0.0;
    float3 absorption = float3(0.0);
    float surfaceLayer = 0.0;
    float surfaceDepth = 0.0;
    for (uint candidate = 0u; candidate < candidateCount; candidate++) {
        uint record = fullScan ? candidate
            : waterVolumeWord(volumes, 3456u + clusterIndex * 32u + candidate);
        if (record >= recordCount) continue;

        uint baseVector = waterVolumeRecordStart(record);
        float4 bounds = readWaterVolumeVector(volumes, baseVector);
        float4 level = readWaterVolumeVector(volumes, baseVector + 1u);
        if (renderPos.x < bounds.x || renderPos.z < bounds.y ||
            renderPos.x >= bounds.z || renderPos.z >= bounds.w ||
            renderPos.y < level.y || renderPos.y >= level.x) continue;

        if (result.submerged && level.x >= surfaceY) continue;
        float4 optics = readWaterVolumeVector(volumes, baseVector + 2u);
        result.submerged = true;
        surfaceY = level.x;
        absorption = float3(level.zw, optics.x);
        result.penumbraPerMetre = optics.y;
        surfaceLayer = optics.z;
        surfaceDepth = optics.w;
    }
    if (!result.submerged) return result;

    float3 travel = refract(normalize(frame.LightDir.xyz), float3(0.0, 1.0, 0.0), 1.0 / 1.333);
    result.depth = surfaceY - renderPos.y;
    result.pathLength = result.depth / -travel.y;
    result.entry = renderPos - travel * result.pathLength;
    result.entry.y = surfaceY;
    result.transmittance = exp(-absorption * result.pathLength);

    if (surfaceLayer > 0.0) result.transmittance *= underwaterCausticTerm(volumes, causticMap, causticSampler, result, surfaceLayer, surfaceDepth);
    return result;
}
