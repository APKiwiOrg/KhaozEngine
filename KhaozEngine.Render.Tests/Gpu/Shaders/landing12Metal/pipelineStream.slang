struct FrameBlock
{
    float4x4 ViewProjection;
};

[[vk::binding(0, 0)]] ConstantBuffer<FrameBlock> Frame;
[[vk::binding(1, 0)]] Texture2D<float4> Albedo;
[[vk::binding(2, 0)]] SamplerState AlbedoSampler;

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float2 uv : TEXCOORD1;
    [[vk::location(2)]] float4 instanceTint : TEXCOORD2;
};

struct VertexOutput
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    [[vk::location(1)]] float4 tint : TEXCOORD1;
    float4 position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    [[vk::location(1)]] float4 tint : TEXCOORD1;
};

struct FragmentOutput
{
    float4 colour : SV_Target0;
    float4 normal : SV_Target1;
};

[shader("vertex")]
VertexOutput vertexMain(VertexInput input)
{
    VertexOutput output;
    output.uv = input.uv;
    output.tint = input.instanceTint;
    output.position = mul(Frame.ViewProjection, float4(input.position, 1.0));
    return output;
}

[shader("fragment")]
FragmentOutput fragmentMain(FragmentInput input)
{
    FragmentOutput output;
    output.colour = Albedo.Sample(AlbedoSampler, input.uv) * input.tint;
    output.normal = float4(0.0, 0.0, 1.0, 1.0);
    return output;
}
