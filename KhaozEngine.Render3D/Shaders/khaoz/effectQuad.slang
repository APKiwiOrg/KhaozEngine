module "khaoz.effectQuad";

public struct EffectFrameParameters
{
    public float4x4 ViewProj;
    public float4x4 InvViewProj;
    public float4 CamRight;
    public float4 CamUp;
    public float4 CamPosTime;
    public float4 Params;
};

// A polynomial hash avoids backend-dependent sin rounding in the procedural shapes.
public float hash21(float2 p)
{
    p = frac(p * float2(123.34, 345.45));
    p += dot(p, p + 34.345);
    return frac(p.x * p.y);
}

public float vnoise(float2 p)
{
    float2 i = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = hash21(i);
    float b = hash21(i + float2(1.0, 0.0));
    float c = hash21(i + float2(0.0, 1.0));
    float d = hash21(i + float2(1.0, 1.0));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}
