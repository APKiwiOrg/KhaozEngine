struct BoneParameters
{
#if defined(SPLIT_UNIFORMS)
    float4x4 Mvp;
#endif
    float4x4 Bones[128];
};

[[vk::binding(0, 0)]] ConstantBuffer<BoneParameters> Palette;

#if defined(SPLIT_UNIFORMS)
struct FrameParameters
{
    float4 Tint;
};

[[vk::binding(0, 1)]] ConstantBuffer<FrameParameters> Frame;
#endif

struct VertexInput
{
    [[vk::location(0)]] float2 position : TEXCOORD0;
    [[vk::location(1)]] float boneIndex : TEXCOORD1;
};

[shader("vertex")]
float4 vertexMain(VertexInput input) : SV_Position
{
    float4 p = mul(Palette.Bones[int(input.boneIndex)], float4(input.position, 0.0, 1.0));
    float4 position = float4(p.xy, 0.0, 1.0);
#if defined(SPLIT_UNIFORMS)
    return mul(Palette.Mvp, position);
#else
    return position;
#endif
}

[shader("fragment")]
float4 fragmentMain() : SV_Target0
{
#if defined(SPLIT_UNIFORMS)
    return 1.0 + Frame.Tint * 1e-30;
#else
    return 1.0;
#endif
}
