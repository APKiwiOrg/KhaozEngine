module "khaoz.pointcaster";

public struct PointFace
{
    public float4x4 LightVp;
    public float4 LightPosRadius;
    public float4 Noise;
    public float4 Near;
    public float4 ExclusionMin;
    public float4 ExclusionMax;
};

public bool pointShadowExcluded(float3 worldPosition, PointFace face)
{
    return all(worldPosition >= face.ExclusionMin.xyz) && all(worldPosition <= face.ExclusionMax.xyz);
}

public float pointShadowDistance(float toLight, float radius)
{
    return saturate(toLight / max(radius, 1e-4));
}
