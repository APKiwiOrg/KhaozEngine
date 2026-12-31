module "khaoz.canvas_shadow";

float gaussianCDF(float x)
{
    float u = abs(x);
    float t = 1.0 / (1.0 + 0.2316419 * u);
    float poly = ((((1.330274429 * t - 1.821255978) * t + 1.781477937) * t
        - 0.356563782) * t + 0.319381530) * t;
    float upper = exp(-0.5 * u * u) * 0.3989422804 * poly;
    return x >= 0 ? 1 - upper : upper;
}

float cornerInset(float radius, float fromEdge)
{
    float x = max(radius - fromEdge, 0);
    return radius - sqrt(max((radius - x) * (radius + x), 0));
}

float2 verticalSection(float x, float4 box, float4 radii)
{
    float2 left = float2(cornerInset(radii.x, x - box.x), cornerInset(radii.w, x - box.x));
    float2 right = float2(cornerInset(radii.y, box.z - x), cornerInset(radii.z, box.z - x));
    float2 inset = max(left, right);
    return float2(box.y + inset.x, box.w - inset.y);
}

float integrateSection(float2 p, float4 box, float4 radii, float sigma, float begin, float end)
{
    const float4 nodes = float4(0.1834346425, 0.5255324099, 0.7966664774, 0.9602898565);
    const float4 weights = float4(0.3626837834, 0.3137066459, 0.2223810345, 0.1012285363);
    if (end <= begin)
        return 0;
    float middle = (begin + end) * 0.5;
    float halfWidth = (end - begin) * 0.5;
    float integral = 0;
    for (uint index = 0; index < 4; ++index)
    {
        for (int sign = -1; sign <= 1; sign += 2)
        {
            float unitX = middle + sign * nodes[index] * halfWidth;
            float2 edge = (verticalSection(p.x + unitX * sigma, box, radii) - p.y) / sigma;
            integral += weights[index] * exp(-0.5 * unitX * unitX) * (gaussianCDF(edge.y) - gaussianCDF(edge.x));
        }
    }
    return integral * halfWidth * 0.3989422804;
}

public float gaussianRoundedBox(float2 p, float4 box, float4 radii, float sigma)
{
    if (any(box.xy >= box.zw))
        return 0;
    float2 x = clamp((box.xz - p.x) / sigma, -4, 4);
    if (x.y <= x.x)
        return 0;
    float left = clamp((box.x + max(radii.x, radii.w) - p.x) / sigma, x.x, x.y);
    float right = clamp((box.z - max(radii.y, radii.z) - p.x) / sigma, left, x.y);
    float yc = (gaussianCDF((box.w - p.y) / sigma) - gaussianCDF((box.y - p.y) / sigma));
    float middle = yc * (gaussianCDF(right) - gaussianCDF(left));
    return saturate(middle + integrateSection(p, box, radii, sigma, x.x, left)
        + integrateSection(p, box, radii, sigma, right, x.y));
}


public float gaussianStraightEdge(float2 edge)
{
    return (gaussianCDF(edge.y) - gaussianCDF(edge.x)) * (gaussianCDF(4) - gaussianCDF(-4));
}
