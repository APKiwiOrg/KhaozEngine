struct LineParameters
{
    float4x4 ViewProj;
};

[[vk::binding(0, 0)]] ConstantBuffer<LineParameters> U;

struct LineVertex
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(1)]] float4 Color : TEXCOORD1;
};

struct LineVaryings
{
    [[vk::location(0)]] float4 vColor : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
LineVaryings vertexMain(LineVertex input)
{
    return { input.Color, mul(U.ViewProj, float4(input.Position, 1.0)) };
}

[shader("fragment")]
float4 fragmentMain([[vk::location(0)]] float4 vColor : TEXCOORD0) : SV_Target0
{
    return vColor;
}
