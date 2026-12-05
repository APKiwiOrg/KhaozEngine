struct Tint
{
    float4 value;
};

[[vk::binding(0, 0)]] ConstantBuffer<Tint> First;
[[vk::binding(0, 1)]] ConstantBuffer<Tint> Second;

float4 combine(float4 a, float4 b)
{
    return float4(a.r, b.g, a.g + b.r, 1.0);
}

struct VertexInput
{
    [[vk::location(0)]] float2 position : TEXCOORD0;
};

#ifdef TWO_IN_FRAGMENT
[shader("vertex")]
float4 vertexMain(VertexInput input) : SV_Position
{
    return float4(input.position, 0.0, First.value.a);
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return combine(First.value, Second.value);
}
#else
struct VertexOutput
{
    [[vk::location(0)]] float4 tint : TEXCOORD0;
    float4 position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] float4 tint : TEXCOORD0;
};

[shader("vertex")]
VertexOutput vertexMain(VertexInput input)
{
    VertexOutput output;
#ifdef TWO_IN_VERTEX
    output.tint = combine(First.value, Second.value);
#else
    output.tint = First.value;
#endif
    output.position = float4(input.position, 0.0, 1.0);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
#ifdef TWO_IN_VERTEX
    return input.tint;
#else
    return combine(input.tint, Second.value);
#endif
}
#endif
