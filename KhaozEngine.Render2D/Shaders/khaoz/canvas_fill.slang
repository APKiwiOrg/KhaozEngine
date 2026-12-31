module "khaoz.canvas_fill";

float stopAt(ByteAddressBuffer fills, uint offset, uint index)
{
    return asfloat(fills.Load(offset + 48u + index * 4u));
}

float4 colorAt(ByteAddressBuffer fills, uint offset, uint index)
{
    float4 color = asfloat(fills.Load4(offset + 80u + index * 16u));
    return float4(color.rgb * color.a, color.a);
}

public float4 fillColor(ByteAddressBuffer fills, uint offset, uint4 meta, float2 p)
{
    float4 color = colorAt(fills, offset, 0u);
    if (meta.x == 0u)
        return color;
    float4 geometry = asfloat(fills.Load4(offset + 16u));
    float2 delta = p - geometry.xy;
    float t = meta.x == 1u
        ? dot(delta, geometry.zw) / dot(geometry.zw, geometry.zw)
        : length(delta / geometry.zw);
    for (uint index = 1u; index < meta.y; ++index)
    {
        float lower = stopAt(fills, offset, index - 1u);
        float upper = stopAt(fills, offset, index);
        if (t < upper)
            return lerp(color, colorAt(fills, offset, index), saturate((t - lower) / (upper - lower)));
        color = colorAt(fills, offset, index);
    }
    return color;
}
