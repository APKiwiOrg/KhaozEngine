import khaoz.fullscreen;

struct TintParams { float4 Tint; };

[[vk::binding(0, 0)]] ConstantBuffer<TintParams> Params;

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
    Varyings output;
    output.Colour = Params.Tint;
    output.Position = fullscreenTriangle(vertexId).position;
    return output;
}

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    return input.Colour;
}
