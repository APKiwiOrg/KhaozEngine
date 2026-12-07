import landing12Graphics.outlineReference;

struct OutlineDraw
{
    float4x4 ViewProj;
    float4x4 World;
    float4 Color;
    float4 Params;
    float4 InteriorCutWindow;
    float4 InteriorCutHeights;
};

[[vk::binding(0, 0)]] ConstantBuffer<OutlineDraw> Draw;
[[vk::binding(0, 1)]] Texture2D<float4> InteriorCut;
// The interior-cut layout includes a sampler even though the comparator uses integer texel loads.
[[vk::binding(1, 1)]] SamplerState Samp;

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
};

struct Varyings
{
    [[vk::location(0)]] float3 worldPosition : TEXCOORD0;
    float4 position : SV_Position;
};

struct Targets
{
    float4 color : SV_Target0;
    float4 normal : SV_Target1;
    float4 depth : SV_Target2;
#if defined(MOTION)
    float4 motion : SV_Target3;
#endif
#if defined(VISIBILITY_SLOT)
#if VISIBILITY_SLOT == 3
    float visibility : SV_Target3;
#elif VISIBILITY_SLOT == 4
    float visibility : SV_Target4;
#endif
#endif
};

[shader("vertex")]
Varyings vertexMain(VertexInput input)
{
    float3 worldNormal = normalize(mul((float3x3)Draw.World, input.normal));
    float4 world = mul(Draw.World, float4(input.position, 1.0));
    world.xyz += worldNormal * Draw.Params.x;
    Varyings output;
    output.worldPosition = world.xyz;
    output.position = mul(Draw.ViewProj, world);
    return output;
}

[shader("fragment")]
Targets fragmentMain([[vk::location(0)]] float3 worldPosition : TEXCOORD0)
{
    Targets output = {};
    if (Draw.Params.y > 0.5 && referenceInteriorCut(InteriorCut, Draw.InteriorCutWindow, Draw.InteriorCutHeights, worldPosition))
    {
        discard;
        return output;
    }
    output.color = Draw.Color;
    return output;
}
