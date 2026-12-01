module "khaoz.resourceProbe";

public struct ProbeValues
{
    public float4 color;
};

public struct ProbeVaryings
{
    [[vk::location(0)]] public float2 uv : TEXCOORD0;
    public float4 position : SV_Position;
};

public ProbeVaryings probeVertex(float2 position)
{
    ProbeVaryings result;
    result.uv = float2(0.375, 0.5) + position * 0.125;
    result.position = float4(position, 0.0, 1.0);
    return result;
}

public float3 probeColor(ProbeValues values, Texture2D<float4> image, SamplerState filter, float2 uv)
{
    return values.color.rgb * 2.0 + image.SampleLevel(filter, uv, 0.0).rgb;
}
