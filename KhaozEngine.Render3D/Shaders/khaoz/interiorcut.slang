module "khaoz.interiorcut";

public bool interiorCut(Texture2D<float4> cutMap, float4 window, float4 heights, float3 renderPosition)
{
    if (window.w <= 0.0) return false;
    float2 cell = (renderPosition.xz - window.xy) * window.z;
    if (any(cell < 0.0) || any(cell >= window.w)) return false;
    uint4 bytes = uint4(round(cutMap.Load(int3(int2(cell), 0)) * 255.0));
    float lo = float(bytes.r * 256u + bytes.g);
    float hi = float(bytes.b * 256u + bytes.a);
    float q = (renderPosition.y - heights.x) * heights.y;
    return hi > lo && q >= lo && q < hi;
}
