module "khaoz.litpacking";

public struct LitFrame
{
    // Column-major storage interprets the host's raw Matrix4x4 rows as columns.
    public float4x4 ViewProj;
    public float4 LightDir;
    public float4 LightColor;
    public float4 Ambient;
    public float4 Params;
    public float4 FillDir;
    public float4 FillColor;
    public float4 CameraPos;
    public float4 PointPosRadius[16];
    public float4 PointColorIntensity[16];
    public float4x4 ShadowMat[4];
    public float4 ShadowParams;
    public float4 ShadowParams2;
    public float4 ShadowNormalOffsets;
    public float4 RenderOrigin;
    public float4 PointShadowParams[16];
    public float4 PointShadowAtlas;
    public float4 PointShadowFilter;
    public float4 PointShadowTransientAtlas;
    public float4 ClusterDepth;
    public float4 ClusterCamera;
    public float4 InteriorCutWindow;
    public float4 InteriorCutHeights;
    public float4 IndirectParams;
    public float4 IrradianceSH[9];
};

public struct LitMaterialParameters
{
    public float4 MaterialEmissive;
};

public struct LitSkinnedDraw
{
    public float4x4 Model;
    public float4x4 P;
};

public struct LitBonePalette
{
    public float4x4 Bones[128];
};

public struct LitPreviousBonePalette
{
    public float4x4 PreviousModel;
    public float4x4 Bones[128];
};

public float4x4 blendSkinMatrix(ConstantBuffer<LitBonePalette> palette, float4 indices, float4 weights)
{
    if (weights.x + weights.y + weights.z + weights.w < 1e-8)
        return float4x4(1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);
    return palette.Bones[int(indices.x)] * weights.x
        + palette.Bones[int(indices.y)] * weights.y
        + palette.Bones[int(indices.z)] * weights.z
        + palette.Bones[int(indices.w)] * weights.w;
}

// FXC reports an operand type mismatch when dynamically indexing a lane of a storage buffer vector.
public uint pickPackedLane(uint4 value, uint lane)
{
    if (lane == 0u) return value.x;
    if (lane == 1u) return value.y;
    if (lane == 2u) return value.z;
    return value.w;
}
