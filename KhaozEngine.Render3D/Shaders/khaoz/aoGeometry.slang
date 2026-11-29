module "khaoz.aoGeometry";

public struct AoParameters
{
    public float4x4 InverseProjection;
    public float4x4 View;
    public float4 ProjectionScale;
    public float4 Params;
};

public int2 textureSize(Texture2D<float> texture)
{
    uint width, height;
    texture.GetDimensions(width, height);
    return int2(width, height);
}

public int2 guidePixel(int2 halfPixel, int2 fullSize)
{
    return min(halfPixel * 2 + 1, fullSize - 1);
}

public float4 diffuseAt(Texture2D<float4> diffuse, int2 pixel)
{
    return diffuse.Load(int3(pixel, 0));
}

public float depthAt(Texture2D<float> deviceDepth, int2 pixel)
{
    return deviceDepth.Load(int3(pixel, 0));
}

public bool covered(Texture2D<float4> diffuse, int2 pixel, float depth, float backgroundDepth)
{
    return depth != backgroundDepth || diffuseAt(diffuse, pixel).a > 0.5;
}

public float3 viewPosition(float4x4 inverseProjection, int2 pixel, float depth, int2 fullSize)
{
    // Device depth is already zero-to-one and the source texels start at the top left.
    float2 ndc = ((float2(pixel) + 0.5) / float2(fullSize) * 2.0 - 1.0) * float2(1.0, -1.0);
    float4 view = mul(inverseProjection, float4(ndc, depth, 1.0));
    return view.xyz / view.w;
}

public float3 viewNormal(float4x4 view, Texture2D<float4> geometryNormal, int2 pixel)
{
    float3 normal = geometryNormal.Load(int3(pixel, 0)).xyz * 2.0 - 1.0;
    return normalize(mul((float3x3)view, normal));
}
