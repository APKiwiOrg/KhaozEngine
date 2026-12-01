module "khaoz.pointcaster";

public struct PointFace
{
    public float4x4 LightVp;
    public float4 LightPosRadius;
    public float4 Noise;
    public float4 Near;
    public float4 ExclusionMin;
    public float4 ExclusionMax;
#if defined(KHAOZ_DISSOLVE) && !defined(KHAOZ_SKINNED)
    public float4 InteriorCutWindow;
    public float4 InteriorCutHeights;
#endif
};

public float pointShadowDistance(float3 worldPosition, PointFace face)
{
    float toLight = length(worldPosition - face.LightPosRadius.xyz);
    if (toLight < face.Near.x) discard;
    if (all(worldPosition >= face.ExclusionMin.xyz) && all(worldPosition <= face.ExclusionMax.xyz))
        discard;
    return saturate(toLight / max(face.LightPosRadius.w, 1e-4));
}
