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

bool survivesRigidAlpha(float2 uv, float2 uvDx, float2 uvDy)
{
    return !(Draw.Params.x > 0.0 && Albedo.SampleGrad(AlbedoSamp, uv, uvDx, uvDy).a < Draw.Params.x);
}

[shader("fragment")]
float fullMask(
    [[vk::location(0)]] float2 uv : TEXCOORD0,
    [[vk::location(1)]] float3 worldPosition : TEXCOORD1) : SV_Target0
{
    float2 uvDx = ddx(uv);
    float2 uvDy = ddy(uv);
    if (rejectedByInteriorCut(worldPosition))
    {
        discard;
        return 0.0;
    }
    if (!survivesRigidAlpha(uv, uvDx, uvDy))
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
    float2 uvDx = ddx(input.uv);
    float2 uvDy = ddy(input.uv);
    if (rejectedByInteriorCut(input.worldPosition))
    {
        discard;
        return rejected;
    }
    if (!survivesRigidAlpha(input.uv, uvDx, uvDy))
    {
        discard;
        return rejected;
    }
    float3 dissolvePosition = Draw.Params.w > 0.5 ? input.worldPosition + Draw.RenderOrigin.xyz : input.worldPosition;
    if (!survivesOutlineDissolve(Draw.Params.y, Draw.Params.z, dissolvePosition))
    {
        discard;
        return rejected;
    }
    return visibleMaskTargets(input.position.z, depthSlope);
}
