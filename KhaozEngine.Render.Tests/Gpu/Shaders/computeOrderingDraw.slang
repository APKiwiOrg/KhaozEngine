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

float4 position(uint vertex)
{
    let corner = float2((vertex << 1) & 2, vertex & 2);
    return float4(corner * 2.0 - 1.0, 0.0, 1.0);
}

[shader("vertex")]
VertexOutput tintVertex(uint vertex : SV_VertexID)
{
    VertexOutput output;
    output.Colour = Tint.Colour;
    output.Position = position(vertex);
    return output;
}

#if defined(COMPUTE_ORDER_READER)
[shader("vertex")]
VertexOutput readerVertex(uint vertex : SV_VertexID)
{
    VertexOutput output;
    output.Colour = float4(asfloat(ValueBuf.Load3(0)), Tint.Colour.a);
    output.Position = position(vertex);
    return output;
}
#endif

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    return input.Colour;
}
