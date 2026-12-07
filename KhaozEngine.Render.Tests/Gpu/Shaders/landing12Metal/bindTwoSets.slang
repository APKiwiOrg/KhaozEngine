struct FrameValues
{
    float4x4 ViewProj;
};

struct MaterialValues
{
    float4 Tint;
};

struct ObjectValues
{
    float4 Model;
};

[[vk::binding(0, 0)]] ConstantBuffer<FrameValues> Frame;
[[vk::binding(1, 0)]] ConstantBuffer<MaterialValues> Material;
[[vk::binding(0, 1)]] ConstantBuffer<ObjectValues> Object;

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
};

[shader("vertex")]
float4 vertexMain(VertexInput input) : SV_Position
{
    return mul(Frame.ViewProj, float4(input.position + Object.Model.xyz + Material.Tint.xyz, 1.0));
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
    return Material.Tint * Object.Model * transpose(Frame.ViewProj)[0];
}
