struct FrameValues
{
    float4x4 ViewProj;
};

struct MaterialValues
{
    float4 Tint;
};

[[vk::binding(0, 0)]] ConstantBuffer<FrameValues> Frame;
[[vk::binding(1, 0)]] ConstantBuffer<MaterialValues> Material;
[[vk::binding(2, 0)]] Texture2D<float4> Albedo;
[[vk::binding(3, 0)]] SamplerState Samp;

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
};

[shader("vertex")]
float4 vertexMain(VertexInput input) : SV_Position
{
    float3 position = input.position;
#ifdef VERTEX_SAMPLES_TEXTURE
    position += Albedo.SampleLevel(Samp, float2(0.5), 0.0).xyz;
#endif
    return mul(Frame.ViewProj, float4(position, 1.0));
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return Albedo.Sample(Samp, float2(0.5)) * Material.Tint * transpose(Frame.ViewProj)[0];
}
