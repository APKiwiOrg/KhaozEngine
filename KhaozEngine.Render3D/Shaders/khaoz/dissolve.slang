module "khaoz.dissolve";

float dissolveHash(float3 p)
{
    return frac(sin(dot(p, float3(12.9898, 78.233, 37.719))) * 43758.5453);
}
#if defined(KHAOZ_PRESCALED_DISSOLVE)
public float dissolveMaskScaled(float3 p)
{
#else
public float dissolveMask(float3 worldPosition)
{
    float3 p = worldPosition * 6.0;
#endif
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = dissolveHash(i + float3(0, 0, 0)), n100 = dissolveHash(i + float3(1, 0, 0));
    float n010 = dissolveHash(i + float3(0, 1, 0)), n110 = dissolveHash(i + float3(1, 1, 0));
    float n001 = dissolveHash(i + float3(0, 0, 1)), n101 = dissolveHash(i + float3(1, 0, 1));
    float n011 = dissolveHash(i + float3(0, 1, 1)), n111 = dissolveHash(i + float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
               lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
}

public bool survivesDissolve(float mask, float threshold, float complement)
{
    return complement > 0.5 ? mask < threshold : mask >= threshold;
}

public float dissolveEdge(float mask, float threshold, float width)
{
    return 1.0 - smoothstep(threshold, threshold + max(width, 1e-3), mask);
}
