module "khaoz.canvas_clips";

import khaoz.canvas_shapes;

public float2 mapPoint(float4 rowX, float4 rowY, float2 point)
{
    float3 affine = float3(point, 1);
    return float2(dot(rowX.xyz, affine), dot(rowY.xyz, affine));
}

public float localPixelRadius(float4 rowX, float4 rowY)
{
    float2 extent = 0.5 * float2(abs(rowX.x) + abs(rowX.y), abs(rowY.x) + abs(rowY.y));
    return length(extent);
}

public int clipRegion(ByteAddressBuffer clips, uint head, float2 point)
{
    int region = 1;
    while (head != 0)
    {
        uint offset = (head - 1u) * 80u;
        float4 bounds = asfloat(clips.Load4(offset));
        float4 radii = asfloat(clips.Load4(offset + 16u));
        float4 rowX = asfloat(clips.Load4(offset + 32u));
        float4 rowY = asfloat(clips.Load4(offset + 48u));
        float distance = roundedDistance(bounds, radii, mapPoint(rowX, rowY, point));
        float pixelRadius = localPixelRadius(rowX, rowY);
        if (distance > pixelRadius)
            return -1;
        if (distance >= -pixelRadius)
            region = 0;
        head = clips.Load(offset + 64u);
    }
    return region;
}

public bool clipContains(ByteAddressBuffer clips, uint head, float2 point)
{
    while (head != 0)
    {
        uint offset = (head - 1u) * 80u;
        float4 bounds = asfloat(clips.Load4(offset));
        float4 radii = asfloat(clips.Load4(offset + 16u));
        float4 rowX = asfloat(clips.Load4(offset + 32u));
        float4 rowY = asfloat(clips.Load4(offset + 48u));
        if (roundedDistance(bounds, radii, mapPoint(rowX, rowY, point)) > 0)
            return false;
        head = clips.Load(offset + 64u);
    }
    return true;
}
