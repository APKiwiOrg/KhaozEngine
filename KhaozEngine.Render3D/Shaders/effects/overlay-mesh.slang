#include "model-preserve.slang"

struct DrawParameters
{
    float4x4 ViewProj;
    float4x4 World;
};

[[vk::binding(0, 0)]] ConstantBuffer<DrawParameters> Draw;

struct OverlayVertex
{
    [[vk::location(0)]] float3 Position : TEXCOORD0;
    [[vk::location(1)]] float3 Normal : TEXCOORD1;
    [[vk::location(2)]] float4 Color : TEXCOORD2;
    [[vk::location(3)]] float2 TexCoord : TEXCOORD3;
    [[vk::location(4)]] float4 Tangent : TEXCOORD4;
};

struct OverlayVaryings
{
    [[vk::location(0)]] float4 vColor : TEXCOORD0;
    float4 position : SV_Position;
};

[shader("vertex")]
OverlayVaryings vertexMain(OverlayVertex input)
{
    float4 world = mul(Draw.World, float4(input.Position, 1.0));
    // FXC/WARP needs a contiguous live input signature for the full ModelVertex stream.
    world.x += (input.Normal.x + input.TexCoord.x + input.Tangent.x) * 1e-30;
    return { input.Color, mul(Draw.ViewProj, world) };
}

[shader("fragment")]
PreservedModelOutputs fragmentMain([[vk::location(0)]] float4 vColor : TEXCOORD0)
{
    return preserveModelOutputs(vColor);
}
