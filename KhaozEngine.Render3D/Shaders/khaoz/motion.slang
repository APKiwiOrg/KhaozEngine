module "khaoz.motion";

import khaoz.litpacking;

public struct MotionFrameParameters
{
    public float4x4 CurViewProj;
    public float4x4 PrevViewProj;
    public float4 Params;
};

public float4 previousMotionClip(MotionFrameParameters frame, float4 currentClip, float4 previousWorld)
{
    return frame.Params.x > 0.5 ? mul(frame.PrevViewProj, previousWorld) : currentClip;
}

public float4 modelMotion(float4 currentClip, float4 previousClip)
{
    float2 motion = previousClip.w <= 1e-6 ? float2(2.0) :
        clamp((currentClip.xy / currentClip.w - previousClip.xy / previousClip.w) * float2(0.5, -0.5), -2.0, 2.0);
    return float4(motion, 0.0, 1.0);
}

public float4 previousSkinnedWorld(ConstantBuffer<LitPreviousBonePalette> palette,
    float3 position, float4 indices, float4 weights)
{
    float4 rest = float4(position, 1.0);
    if (weights.x + weights.y + weights.z + weights.w >= 1e-8)
    {
        float4x4 skin = palette.Bones[int(indices.x)] * weights.x
            + palette.Bones[int(indices.y)] * weights.y
            + palette.Bones[int(indices.z)] * weights.z
            + palette.Bones[int(indices.w)] * weights.w;
        rest = mul(skin, rest);
    }
    return mul(palette.PreviousModel, rest);
}
