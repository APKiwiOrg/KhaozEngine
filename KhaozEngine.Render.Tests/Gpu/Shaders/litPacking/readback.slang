import khaoz.fullscreen;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.watervolumes;

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> Frame;
[[vk::binding(1, 0)]] StructuredBuffer<PointLightRecord> PointLights;
[[vk::binding(2, 0)]] StructuredBuffer<uint4> PointLightClusters;
[[vk::binding(3, 0)]] ConstantBuffer<LitSkinnedDraw> DrawBlock;
[[vk::binding(4, 0)]] Texture2D<float4> MarkerImage;
[[vk::binding(5, 0)]] SamplerState MarkerSampler;
[[vk::binding(6, 0)]] StructuredBuffer<uint4> WaterVolumes;
[[vk::binding(7, 0)]] ConstantBuffer<LitMaterialParameters> Material;
[[vk::binding(0, 1)]] ConstantBuffer<LitBonePalette> Palette;
[[vk::binding(1, 1)]] ConstantBuffer<LitPreviousBonePalette> PreviousPalette;

struct ProbeVaryings
{
    [[vk::location(0)]] nointerpolation float4 view : TEXCOORD0;
    [[vk::location(1)]] nointerpolation float4 draw : TEXCOORD1;
    [[vk::location(2)]] nointerpolation float4 tint : TEXCOORD2;
    [[vk::location(3)]] nointerpolation float4 emissive : TEXCOORD3;
    [[vk::location(4)]] nointerpolation float4 specular : TEXCOORD4;
    [[vk::location(5)]] nointerpolation float4 flags : TEXCOORD5;
    [[vk::location(6)]] nointerpolation float4 bone126 : TEXCOORD6;
    [[vk::location(7)]] nointerpolation float4 bone127 : TEXCOORD7;
    [[vk::location(8)]] nointerpolation float4 previousModel : TEXCOORD8;
    [[vk::location(9)]] nointerpolation float4 previousBone127 : TEXCOORD9;
    float4 position : SV_Position;
};

static const float4 Probe = float4(2, -1, 3, 1);

[shader("vertex")]
ProbeVaryings vertexMain(uint vertexId : SV_VertexID)
{
    ProbeVaryings output;
    output.view = mul(Frame.ViewProj, Probe);
    output.draw = mul(DrawBlock.Model, Probe);
    float4x4 parameters = transpose(DrawBlock.P);
    output.tint = parameters[0];
    output.emissive = parameters[1];
    output.specular = parameters[2];
    output.flags = parameters[3];
    output.bone126 = mul(Palette.Bones[126], Probe);
    output.bone127 = mul(Palette.Bones[127], Probe);
    output.previousModel = mul(PreviousPalette.PreviousModel, Probe);
    output.previousBone127 = mul(PreviousPalette.Bones[127], Probe);
    output.position = fullscreenTriangle(vertexId).position;
    return output;
}

[shader("fragment")]
float4 fragmentMain(ProbeVaryings input) : SV_Target0
{
    switch (int(input.position.x))
    {
    case 0: return input.view;
    case 1: return Frame.PointPosRadius[0];
    case 2: return Frame.PointPosRadius[15];
    case 3: return Frame.PointColorIntensity[15];
    case 4: return mul(Frame.ShadowMat[3], Probe);
    case 5: return Frame.ShadowParams;
    case 6: return Frame.RenderOrigin;
    case 7: return Frame.PointShadowParams[15];
    case 8: return Frame.PointShadowAtlas;
    case 9: return Frame.PointShadowFilter;
    case 10: return Frame.PointShadowTransientAtlas;
    case 11: return Frame.ClusterDepth;
    case 12: return Frame.ClusterCamera;
    case 13: return Frame.InteriorCutWindow;
    case 14: return Frame.InteriorCutHeights;
    case 15: return Frame.IndirectParams;
    case 16: return Frame.IrradianceSH[8];
    case 17: return input.draw;
    case 18: return input.tint;
    case 19: return input.emissive;
    case 20: return input.specular;
    case 21: return input.flags;
    case 22: return input.bone126;
    case 23: return input.bone127;
    case 24: return Material.MaterialEmissive;
    case 25: return PointLights[0].PosRadius;
    case 26: return PointLights[0].ColorIntensity;
    case 27: return PointLights[0].ShadowParams;
    case 28: return PointLights[1].PosRadius;
    case 29: return PointLights[1].ColorIntensity;
    case 30: return PointLights[1].ShadowParams;
    case 31:
        uint count, offset;
        readPointLightClusterHeader(PointLightClusters, 5, count, offset);
        return float4(float(offset), float(count), float(clusteredPointLightIndex(PointLightClusters, offset)), 1.0);
    case 32: return MarkerImage.SampleLevel(MarkerSampler, float2(0.5), 0.0);
    case 33: return readWaterVolume(WaterVolumes, 0).bounds;
    case 34: return readWaterVolume(WaterVolumes, 0).level;
    case 35: return readWaterVolume(WaterVolumes, 0).optics;
    case 36: return readWaterVolume(WaterVolumes, 1).bounds;
    case 37: return readWaterVolume(WaterVolumes, 1).level;
    case 38: return readWaterVolume(WaterVolumes, 1).optics;
    case 39: return input.previousModel;
    case 40: return input.previousBone127;
    case 41: return Frame.ShadowParams2;
    case 42: return Frame.ShadowNormalOffsets;
    default: return float4(0.0);
    }
}
