import khaoz.fullscreen;
import khaoz.litpacking;
import khaoz.lighting;
import khaoz.watervolumes;

[[vk::binding(0, 0)]] ConstantBuffer<LitFrame> Frame;
[[vk::binding(1, 0)]] ByteAddressBuffer PointLights;
[[vk::binding(2, 0)]] ByteAddressBuffer PointLightClusters;
[[vk::binding(3, 0)]] ConstantBuffer<LitSkinnedDraw> DrawBlock;
[[vk::binding(4, 0)]] Texture2D<float4> MarkerImage;
[[vk::binding(5, 0)]] SamplerState MarkerSampler;
[[vk::binding(6, 0)]] ByteAddressBuffer WaterVolumes;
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
    // Independent marker branches keep mixed resource reads out of FXC switch lowering.
    int pixel = int(input.position.x);
    if (pixel == 0) return input.view;
    if (pixel == 1) return Frame.PointPosRadius[0];
    if (pixel == 2) return Frame.PointPosRadius[15];
    if (pixel == 3) return Frame.PointColorIntensity[15];
    if (pixel == 4) return mul(Frame.ShadowMat[3], Probe);
    if (pixel == 5) return Frame.ShadowParams;
    if (pixel == 6) return Frame.RenderOrigin;
    if (pixel == 7) return Frame.PointShadowParams[15];
    if (pixel == 8) return Frame.PointShadowAtlas;
    if (pixel == 9) return Frame.PointShadowFilter;
    if (pixel == 10) return Frame.PointShadowTransientAtlas;
    if (pixel == 11) return Frame.ClusterDepth;
    if (pixel == 12) return Frame.ClusterCamera;
    if (pixel == 13) return Frame.InteriorCutWindow;
    if (pixel == 14) return Frame.InteriorCutHeights;
    if (pixel == 15) return Frame.IndirectParams;
    if (pixel == 16) return Frame.IrradianceSH[8];
    if (pixel == 17) return input.draw;
    if (pixel == 18) return input.tint;
    if (pixel == 19) return input.emissive;
    if (pixel == 20) return input.specular;
    if (pixel == 21) return input.flags;
    if (pixel == 22) return input.bone126;
    if (pixel == 23) return input.bone127;
    if (pixel == 24) return Material.MaterialEmissive;
    if (pixel == 25) return readPointLightRecord(PointLights, 0u).PosRadius;
    if (pixel == 26) return readPointLightRecord(PointLights, 0u).ColorIntensity;
    if (pixel == 27) return readPointLightRecord(PointLights, 0u).ShadowParams;
    if (pixel == 28) return readPointLightRecord(PointLights, 1u).PosRadius;
    if (pixel == 29) return readPointLightRecord(PointLights, 1u).ColorIntensity;
    if (pixel == 30) return readPointLightRecord(PointLights, 1u).ShadowParams;
    if (pixel == 31)
    {
        uint count, offset;
        readPointLightClusterHeader(PointLightClusters, 5, count, offset);
        return float4(float(offset), float(count), float(clusteredPointLightIndex(PointLightClusters, offset)), 1.0);
    }
    if (pixel == 32) return MarkerImage.SampleLevel(MarkerSampler, float2(0.5), 0.0);
    if (pixel == 33) return readWaterVolume(WaterVolumes, 0).bounds;
    if (pixel == 34) return readWaterVolume(WaterVolumes, 0).level;
    if (pixel == 35) return readWaterVolume(WaterVolumes, 0).optics;
    if (pixel == 36) return readWaterVolume(WaterVolumes, 1).bounds;
    if (pixel == 37) return readWaterVolume(WaterVolumes, 1).level;
    if (pixel == 38) return readWaterVolume(WaterVolumes, 1).optics;
    if (pixel == 39) return input.previousModel;
    if (pixel == 40) return input.previousBone127;
    if (pixel == 41) return Frame.ShadowParams2;
    if (pixel == 42) return Frame.ShadowNormalOffsets;
    return float4(0.0);
}
