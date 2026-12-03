import khaoz.interiorcut;

struct SilhouetteDraw
{
    float4x4 ViewProj;
    float4x4 World;
    float4 Color;
    float4 Params;
    float4 InteriorCutWindow;
    float4 InteriorCutHeights;
};

[[vk::binding(0, 0)]] ConstantBuffer<SilhouetteDraw> Draw;
[[vk::binding(0, 1)]] Texture2D<float4> InteriorCut;
[[vk::binding(1, 1)]] SamplerState Samp;

struct SilhouetteVertex
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
};

struct SilhouetteVaryings
{
    [[vk::location(0)]] float3 worldPosition : TEXCOORD0;
    float4 position : SV_Position;
};

struct SilhouetteTargets
{
    float4 color : SV_Target0;
    float4 normal : SV_Target1;
    float4 depth : SV_Target2;
#if defined(KHAOZ_MOTION)
    float4 motion : SV_Target3;
#endif
#if defined(KHAOZ_VISIBILITY_SLOT)
#if KHAOZ_VISIBILITY_SLOT == 3
    float visibility : SV_Target3;
#elif KHAOZ_VISIBILITY_SLOT == 4
    float visibility : SV_Target4;
#endif
#endif
};

[shader("vertex")]
SilhouetteVaryings vertexMain(SilhouetteVertex input)
{
    float3 worldNormal = normalize(mul((float3x3)Draw.World, input.normal));
    float4 world = mul(Draw.World, float4(input.position, 1.0));
    world.xyz += worldNormal * Draw.Params.x;

    SilhouetteVaryings output;
    output.worldPosition = world.xyz;
    output.position = mul(Draw.ViewProj, world);
    return output;
}

[shader("fragment")]
SilhouetteTargets fragmentMain([[vk::location(0)]] float3 worldPosition : TEXCOORD0)
{
    SilhouetteTargets rejected = {};
    if (Draw.Params.y > 0.5 && interiorCut(InteriorCut, Draw.InteriorCutWindow, Draw.InteriorCutHeights, worldPosition))
    {
        discard;
        return rejected;
    }

    SilhouetteTargets output;
    output.color = Draw.Color;
    output.normal = 0.0;
    output.depth = 0.0;
#if defined(KHAOZ_MOTION)
    output.motion = 0.0;
#endif
#if defined(KHAOZ_VISIBILITY_SLOT)
    output.visibility = 0.0;
#endif
    return output;
}
