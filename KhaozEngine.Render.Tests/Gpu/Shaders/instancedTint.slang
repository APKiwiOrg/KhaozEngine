struct VertexInput
{
    [[vk::location(0)]] float2 position : TEXCOORD0;
    [[vk::location(1)]] float4 vertexTint : TEXCOORD1;
    [[vk::location(2)]] float4 instanceTint : TEXCOORD2;
};

struct VertexOutput
{
    float4 tint : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
VertexOutput vertexMain(VertexInput input)
{
    VertexOutput output;
    output.position = float4(input.position, 0.0, 1.0);
    output.tint = float4(input.vertexTint.rg, input.instanceTint.b, 1.0);
    return output;
}

[shader("fragment")]
float4 fragmentMain(VertexOutput input) : SV_Target0
{
    return input.tint;
}
