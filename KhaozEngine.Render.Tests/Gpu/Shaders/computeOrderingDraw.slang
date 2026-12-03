struct TintData { float4 Colour; };

[[vk::binding(0, 0)]] ConstantBuffer<TintData> Tint;
#if defined(COMPUTE_ORDER_READER)
[[vk::binding(0, 1)]] ByteAddressBuffer ValueBuf;
#endif

struct VertexOutput
{
    [[vk::location(0)]] float4 Colour : TEXCOORD0;
    float4 Position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] float4 Colour : TEXCOORD0;
};

[shader("vertex")]
VertexOutput tintVertex([[vk::location(0)]] float2 position : TEXCOORD0)
{
    VertexOutput output;
    output.Colour = Tint.Colour;
    output.Position = float4(position, 0.0, 1.0);
    return output;
}

#if defined(COMPUTE_ORDER_READER)
[shader("vertex")]
VertexOutput readerVertex([[vk::location(0)]] float2 position : TEXCOORD0)
{
    VertexOutput output;
    output.Colour = float4(asfloat(ValueBuf.Load3(0)), Tint.Colour.a);
    output.Position = float4(position, 0.0, 1.0);
    return output;
}
#endif

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    return input.Colour;
}
