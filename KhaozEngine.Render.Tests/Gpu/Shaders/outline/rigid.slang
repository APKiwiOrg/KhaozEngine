import khaoz.interiorcut;
import outline.mask;

struct RigidOutlineDraw
{
    float4x4 ViewProj;
    float4x4 World;
    float4 Params;
    float4 RenderOrigin;
    float4 InteriorCutWindow;
    float4 InteriorCutHeights;
};

[[vk::binding(0, 0)]] ConstantBuffer<RigidOutlineDraw> Draw;
[[vk::binding(0, 1)]] Texture2D<float4> Albedo;
[[vk::binding(1, 1)]] SamplerState AlbedoSamp;
[[vk::binding(0, 2)]] Texture2D<float4> InteriorCut;
[[vk::binding(1, 2)]] SamplerState Samp;

struct RigidOutlineVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
};

[shader("vertex")]
MaskVaryings vertexMain(RigidOutlineVertex input)
{
    float4 world = mul(Draw.World, float4(input.position, 1.0));
    world.x += (input.normal.x + input.color.x) * 1e-30;

    MaskVaryings output;
    output.uv = input.uv;
    output.worldPosition = Draw.Params.w > 0.5 ? world.xyz : world.xyz + Draw.RenderOrigin.xyz;
    output.position = mul(Draw.ViewProj, world);
    return output;
}

bool rejectedByInteriorCut(float3 worldPosition)
{
    return Draw.Params.w > 0.5
        && interiorCut(InteriorCut, Draw.InteriorCutWindow, Draw.InteriorCutHeights, worldPosition);
}

[shader("fragment")]
float fullMask(
    [[vk::location(0)]] float2 uv : TEXCOORD0,
    [[vk::location(1)]] float3 worldPosition : TEXCOORD1) : SV_Target0
{
    if (rejectedByInteriorCut(worldPosition)) discard;
    if (!survivesAlpha(Draw.Params.x, Albedo, AlbedoSamp, uv)) discard;
    return 1.0;
}

[shader("fragment")]
VisibleMaskTargets visibleMask(MaskVaryings input)
{
    if (rejectedByInteriorCut(input.worldPosition)) discard;
    if (!survivesAlpha(Draw.Params.x, Albedo, AlbedoSamp, input.uv)) discard;
    float3 dissolvePosition = Draw.Params.w > 0.5 ? input.worldPosition + Draw.RenderOrigin.xyz : input.worldPosition;
    if (!survivesOutlineDissolve(Draw.Params.y, Draw.Params.z, dissolvePosition)) discard;
    return visibleMaskTargets(input.position.z);
}
