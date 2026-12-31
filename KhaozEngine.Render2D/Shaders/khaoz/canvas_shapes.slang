module "khaoz.canvas_shapes";

public float rectCoverage(float4 bounds, float2 p, float2 pixelSize = float2(1, 1))
{
    float2 halfSize = pixelSize * 0.5;
    float2 lo = max(bounds.xy, p - halfSize);
    float2 hi = min(bounds.zw, p + halfSize);
    float2 extent = max(hi - lo, 0) / pixelSize;
    return extent.x * extent.y;
}

public float roundedDistance(float4 bounds, float4 radii, float2 p)
{
    float2 center = (bounds.xy + bounds.zw) * 0.5;
    float2 q = p - center;
    float radius = q.y < 0 ? (q.x < 0 ? radii.x : radii.y) : (q.x < 0 ? radii.w : radii.z);
    float2 edge = abs(q) - (bounds.zw - bounds.xy) * 0.5 + radius;
    return length(max(edge, 0)) + min(max(edge.x, edge.y), 0) - radius;
}

public float roundedCoverage(float4 bounds, float4 radii, float2 p, float2 pixelSize)
{
    float rectangle = rectCoverage(bounds, p, pixelSize);
    float2 halfSize = pixelSize * 0.5;
    float2 lo = p - halfSize;
    float2 hi = p + halfSize;
    bool curve = (radii.x > 0 && lo.x < bounds.x + radii.x && lo.y < bounds.y + radii.x)
        || (radii.y > 0 && hi.x > bounds.z - radii.y && lo.y < bounds.y + radii.y)
        || (radii.z > 0 && hi.x > bounds.z - radii.z && hi.y > bounds.w - radii.z)
        || (radii.w > 0 && lo.x < bounds.x + radii.w && hi.y > bounds.w - radii.w);
    if (!curve || rectangle == 0)
        return rectangle;

    float distance = roundedDistance(bounds, radii, p);
    if (abs(distance) >= length(halfSize))
        return distance < 0 ? 1 : 0;

    int samples = rectangle < 1 ? 16 : 8;
    float2 spacing = pixelSize / samples;
    float removed = 0;
    for (int y = 0; y < samples; ++y)
    {
        for (int x = 0; x < samples; ++x)
        {
            float2 samplePoint = lo + (float2(x, y) + 0.5) * spacing;
            bool inside = all(samplePoint >= bounds.xy) && all(samplePoint <= bounds.zw);
            if (inside && roundedDistance(bounds, radii, samplePoint) > 0)
                removed += 1;
        }
    }
    return max(0, rectangle - removed / (samples * samples));
}

public float arcDistance(float2 q, float4 shape)
{
    float r = length(q);
    float band = shape.x > 0 ? max(shape.x - r, r - shape.y) : r - shape.y;
    if (abs(shape.w) >= 6.2831853)
        return band;
    float begin = min(shape.z, shape.z + shape.w);
    float end = max(shape.z, shape.z + shape.w);
    float beginEdge = sin(begin) * q.x - cos(begin) * q.y;
    float endEdge = cos(end) * q.y - sin(end) * q.x;
    return max(band, abs(shape.w) <= 3.14159265 ? max(beginEdge, endEdge) : min(beginEdge, endEdge));
}

public float arcCoverage(float2 center, float4 shape, float2 p)
{
    float2 q = p - center;
    float distance = arcDistance(q, shape);
    const float halfDiagonal = 0.70710679;
    if (abs(distance) >= halfDiagonal)
        return distance < 0 ? 1 : 0;

    float covered = 0;
    for (int y = 0; y < 8; ++y)
    {
        for (int x = 0; x < 8; ++x)
        {
            float2 samplePoint = q + (float2(x, y) + 0.5) / 8 - 0.5;
            covered += arcDistance(samplePoint, shape) <= 0 ? 1 : 0;
        }
    }
    return covered / 64;
}

public float4 premultiply(float4 color, float coverage, bool additive)
{
    float alpha = saturate(color.a) * coverage;
    return float4(color.rgb * alpha, additive ? 0 : alpha);
}

float frameAxis(float value, float extent, float2 dst, float2 src, float repeatExtent)
{
    if (value < dst.x)
        return src.x * value / max(dst.x, 0.000001);
    if (value >= extent - dst.y)
        return 1 - src.y * (extent - value) / max(dst.y, 0.000001);

    float offset = value - dst.x;
    float fraction = repeatExtent > 0
        ? frac(offset / repeatExtent)
        : offset / max(extent - dst.x - dst.y, 0.000001);
    return src.x + (1 - src.x - src.y) * fraction;
}

public float2 frameUv(float2 p, float2 extent, float4 source, float4 destination, float2 tile, uint flags)
{
    bool horizontalEdge = p.y < destination.y || p.y >= extent.y - destination.w;
    bool verticalEdge = p.x < destination.x || p.x >= extent.x - destination.z;
    float repeatX = (flags & (horizontalEdge ? 8u : 16u)) != 0 ? tile.x : 0;
    float repeatY = (flags & (verticalEdge ? 8u : 16u)) != 0 ? tile.y : 0;
    return float2(frameAxis(p.x, extent.x, destination.xz, source.xz, repeatX),
        frameAxis(p.y, extent.y, destination.yw, source.yw, repeatY));
}
