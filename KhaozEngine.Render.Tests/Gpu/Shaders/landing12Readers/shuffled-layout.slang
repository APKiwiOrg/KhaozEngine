struct TransformParameters { float4x4 mvp; };
struct TintParameters { float4 colour; };

[[vk::binding(0, 0)]] ConstantBuffer<TransformParameters> Transform;
[[vk::binding(2, 1)]] Texture2D<float4> Surface;
[[vk::binding(0, 1)]] SamplerState SurfaceSampler;
[[vk::binding(1, 1)]] ConstantBuffer<TintParameters> Tint;

struct VertexInput
{
    [[vk::location(2)]] float4 weights : TEXCOORD2;
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float2 texCoord : TEXCOORD1;
};

struct Varyings
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
Varyings vertexMain(VertexInput input)
{
    Varyings output;
    output.uv = input.texCoord + input.weights.xy;
    output.position = mul(Transform.mvp, float4(input.position, 1.0));
    return output;
}

[shader("fragment")]
float4 fragmentMain(Varyings input) : SV_Target0
{
    return Surface.Sample(SurfaceSampler, input.uv) * Tint.colour;
}
