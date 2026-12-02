import khaoz.litpacking;
import outline.mask;

struct SkinnedOutlineDraw
{
    float4x4 ViewProj;
    float4x4 World;
    float4 Params;
    float4 RenderOrigin;
};

[[vk::binding(0, 0)]] ConstantBuffer<SkinnedOutlineDraw> Draw;
[[vk::binding(0, 1)]] Texture2D<float4> Albedo;
[[vk::binding(1, 1)]] SamplerState Samp;
[[vk::binding(0, 2)]] ConstantBuffer<LitBonePalette> Palette;

struct SkinnedOutlineVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
    [[vk::location(4)]] float4 boneIndices : TEXCOORD4;
    [[vk::location(5)]] float4 boneWeights : TEXCOORD5;
    [[vk::location(6)]] float4 tangent : TEXCOORD6;
};

[shader("vertex")]
MaskVaryings vertexMain(SkinnedOutlineVertex input)
{
    float4x4 skin = blendSkinMatrix(Palette, input.boneIndices, input.boneWeights);
    float4 local = mul(skin, float4(input.position, 1.0));
    float4 world = mul(Draw.World, local);
    world.x += (input.normal.x + input.color.x + input.boneIndices.x + input.tangent.x) * 1e-30;

    MaskVaryings output;
    output.uv = input.uv;
    output.worldPosition = world.xyz + Draw.RenderOrigin.xyz;
    output.position = mul(Draw.ViewProj, world);
    return output;
}

[shader("fragment")]
float fullMask([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
{
    if (!survivesAlpha(Draw.Params.x, Albedo, Samp, uv))
    {
        discard;
        return 0.0;
    }
    return 1.0;
}

[shader("fragment")]
VisibleMaskTargets visibleMask(MaskVaryings input)
{
    VisibleMaskTargets rejected = {};
    float depthSlope = fwidth(input.position.z);
    if (!survivesAlpha(Draw.Params.x, Albedo, Samp, input.uv))
    {
        discard;
        return rejected;
    }
    if (!survivesOutlineDissolve(Draw.Params.y, Draw.Params.z, input.worldPosition))
    {
        discard;
        return rejected;
    }
    return visibleMaskTargets(input.position.z, depthSlope);
}
