[[vk::binding(0, 0)]] ByteAddressBuffer TotalBuf;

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
VertexOutput vertexMain(uint vertex : SV_VertexID)
{
    let corner = float2((vertex << 1) & 2, vertex & 2);
    VertexOutput output;
    output.Position = float4(corner * 2.0 - 1.0, 0.0, 1.0);
    output.Colour = TotalBuf.Load(0u) == 8390656u ? float4(0, 1, 0, 1) : float4(1, 0, 0, 1);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    return input.Colour;
}
