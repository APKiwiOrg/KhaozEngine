module "landing12Graphics.outlineReference";

public bool referenceInteriorCut(Texture2D<float4> map, float4 window, float4 heights, float3 p)
{
    if (window.w <= 0.0) return false;
    float2 c = (p.xz - window.xy) * window.z;
    if (any(c < 0.0) || any(c >= window.w)) return false;
    uint4 b = uint4(round(map.Load(int3(int2(c), 0)) * 255.0));
    float lo = float(b.r * 256u + b.g);
    float hi = float(b.b * 256u + b.a);
    float q = (p.y - heights.x) * heights.y;
    return hi > lo && q >= lo && q < hi;
}
