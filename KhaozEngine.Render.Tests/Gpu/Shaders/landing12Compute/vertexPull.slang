import khaoz.fullscreen;

struct PullParams { uint4 Base; };

[[vk::binding(0, 0)]] ConstantBuffer<PullParams> Params;
[[vk::binding(1, 0)]] ByteAddressBuffer EntryBuf;

struct Varyings
{
    [[vk::location(0)]] float4 Colour : TEXCOORD0;
    float4 Position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] float4 Colour : TEXCOORD0;
};

[shader("vertex")]
Varyings vertexMain(uint vertexId : SV_VertexID)
{
    uint offset = (Params.Base.x + proceduralVertexIndex(vertexId)) * 32u;
    Varyings output;
    output.Colour = asfloat(EntryBuf.Load4(offset + 16u));
    output.Position = float4(asfloat(EntryBuf.Load2(offset)), 0.0, 1.0);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    return input.Colour;
}
