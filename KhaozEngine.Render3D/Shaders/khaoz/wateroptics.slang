module "khaoz.wateroptics";

import khaoz.waterparameters;

public float opticalBedDepth(WaterParameters water, Texture2D<float4> OpticsTex, float3 waterRelative, float legacyDepth)
{
    if (water.OpticsParams.y < 0.5) return legacyDepth;
    float2 uv = clamp((waterRelative.xz - water.OpticsRect.xy) * water.OpticsRect.zw, float2(0.0), float2(1.0));
    int2 dimensions = int2(water.OpticsParams.zw);
    float2 lattice = uv * float2(dimensions - int2(1));
    int2 p = min(int2(floor(lattice)), dimensions - int2(2));
    float2 t = lattice - float2(p);
    float a = OpticsTex.Load(int3(p, 0)).r;
    float b = OpticsTex.Load(int3(p + int2(1, 0), 0)).r;
    float c = OpticsTex.Load(int3(p + int2(0, 1), 0)).r;
    float d = OpticsTex.Load(int3(p + int2(1, 1), 0)).r;
    // Keep signed depths through interpolation so the feather follows the true waterline.
    float restDepth = a * (1.0 - t.x) * (1.0 - t.y) + b * t.x * (1.0 - t.y)
        + c * (1.0 - t.x) * t.y + d * t.x * t.y;
    return max(0.0, restDepth + waterRelative.y - water.OpticsParams.x);
}

public float2 waterNdc(float2 pixel, float2 size)
{
    return float2(pixel.x / size.x * 2.0 - 1.0, 1.0 - pixel.y / size.y * 2.0);
}
