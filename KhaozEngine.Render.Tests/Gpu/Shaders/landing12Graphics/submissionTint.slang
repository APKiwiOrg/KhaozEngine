struct TintParameters
{
    float4 color;
};

[[vk::binding(0, 0)]] ConstantBuffer<TintParameters> Tint;

[shader("vertex")]
float4 vertexMain([[vk::location(0)]] float2 position : TEXCOORD0) : SV_Position
{
    return float4(position, 0.0, 1.0);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return Tint.color;
}
