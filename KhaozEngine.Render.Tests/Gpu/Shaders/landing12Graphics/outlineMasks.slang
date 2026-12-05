import landing12Graphics.outlineReference;

struct OutlineDraw
{
    float4x4 ViewProj;
    float4x4 World;
    float4 Params;
    float4 RenderOrigin;
#if !defined(SKINNED_MASK)
    float4 InteriorCutWindow;
    float4 InteriorCutHeights;
#endif
};

[[vk::binding(0, 0)]] ConstantBuffer<OutlineDraw> Draw;
[[vk::binding(0, 1)]] Texture2D<float4> Albedo;
[[vk::binding(1, 1)]] SamplerState AlbedoSamp;

#if defined(SKINNED_MASK)
struct BonePalette
{
    float4x4 bones[128];
};

[[vk::binding(0, 2)]] ConstantBuffer<BonePalette> Palette;
#else
[[vk::binding(0, 2)]] Texture2D<float4> InteriorCut;
// The interior-cut layout includes a sampler even though the comparator uses integer texel loads.
[[vk::binding(1, 2)]] SamplerState Samp;
#endif

struct VertexInput
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
    [[vk::location(3)]] float2 uv : TEXCOORD3;
#if defined(SKINNED_MASK)
    [[vk::location(4)]] float4 boneIndices : TEXCOORD4;
    [[vk::location(5)]] float4 boneWeights : TEXCOORD5;
    [[vk::location(6)]] float4 tangent : TEXCOORD6;
#endif
};

struct Varyings
{
    [[vk::location(0)]] float2 uv : TEXCOORD0;
    [[vk::location(1)]] float3 worldPosition : TEXCOORD1;
    float4 position : SV_Position;
};

struct VisibleTargets
{
    float2 coverage : SV_Target0;
    float depth : SV_Target1;
    float testDepth : SV_Depth;
};

[shader("vertex")]
Varyings vertexMain(VertexInput input)
{
    float4 local = float4(input.position, 1.0);
    float sink = input.normal.x + input.color.x;
#if defined(SKINNED_MASK)
    float4 weights = input.boneWeights;
    float4 indices = input.boneIndices;
    float weightSum = weights.x + weights.y + weights.z + weights.w;
    float4x4 skin;
    if (weightSum < 1e-8)
        skin = float4x4(1.0, 0.0, 0.0, 0.0, 0.0, 1.0, 0.0, 0.0,
            0.0, 0.0, 1.0, 0.0, 0.0, 0.0, 0.0, 1.0);
    else
        skin = Palette.bones[int(indices.x)] * weights.x + Palette.bones[int(indices.y)] * weights.y
            + Palette.bones[int(indices.z)] * weights.z + Palette.bones[int(indices.w)] * weights.w;
    local = mul(skin, local);
    sink = sink + indices.x + input.tangent.x;
#endif
    float4 world = mul(Draw.World, local);
    world.x += sink * 1e-30;
    Varyings output;
    output.uv = input.uv;
#if defined(SKINNED_MASK)
    output.worldPosition = world.xyz + Draw.RenderOrigin.xyz;
#else
    output.worldPosition = Draw.Params.w > 0.5 ? world.xyz : world.xyz + Draw.RenderOrigin.xyz;
#endif
    output.position = mul(Draw.ViewProj, world);
    return output;
}

float dissolveHash(float3 p)
{
    return frac(sin(dot(p, float3(12.9898, 78.233, 37.719))) * 43758.5453);
}

float dissolveNoise(float3 p)
{
    float3 i = floor(p);
    float3 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float n000 = dissolveHash(i + float3(0, 0, 0)), n100 = dissolveHash(i + float3(1, 0, 0));
    float n010 = dissolveHash(i + float3(0, 1, 0)), n110 = dissolveHash(i + float3(1, 1, 0));
    float n001 = dissolveHash(i + float3(0, 0, 1)), n101 = dissolveHash(i + float3(1, 0, 1));
    float n011 = dissolveHash(i + float3(0, 1, 1)), n111 = dissolveHash(i + float3(1, 1, 1));
    return lerp(lerp(lerp(n000, n100, f.x), lerp(n010, n110, f.x), f.y),
        lerp(lerp(n001, n101, f.x), lerp(n011, n111, f.x), f.y), f.z);
}

bool alphaReject(float2 uv, float2 uvDx, float2 uvDy)
{
#if defined(SKINNED_MASK)
    return Draw.Params.x > 0.0 && Albedo.Sample(AlbedoSamp, uv).a < Draw.Params.x;
#else
    return Draw.Params.x > 0.0 && Albedo.SampleGrad(AlbedoSamp, uv, uvDx, uvDy).a < Draw.Params.x;
#endif
}

#if defined(SKINNED_MASK)
[shader("fragment")]
float fullMask([[vk::location(0)]] float2 uv : TEXCOORD0) : SV_Target0
#else
[shader("fragment")]
float fullMask([[vk::location(0)]] float2 uv : TEXCOORD0,
    [[vk::location(1)]] float3 worldPosition : TEXCOORD1) : SV_Target0
#endif
{
    float2 uvDx = ddx(uv);
    float2 uvDy = ddy(uv);
#if !defined(SKINNED_MASK)
    if (Draw.Params.w > 0.5 && referenceInteriorCut(InteriorCut, Draw.InteriorCutWindow, Draw.InteriorCutHeights, worldPosition))
    {
        discard;
        return 0.0;
    }
#endif
    if (alphaReject(uv, uvDx, uvDy))
    {
        discard;
        return 0.0;
    }
    return 1.0;
}

[shader("fragment")]
VisibleTargets visibleMask(Varyings input)
{
    float2 uvDx = ddx(input.uv);
    float2 uvDy = ddy(input.uv);
    float depthSlope = fwidth(input.position.z);
    VisibleTargets output = {};
    float3 dissolvePosition = input.worldPosition;
#if !defined(SKINNED_MASK)
    if (Draw.Params.w > 0.5)
    {
        if (referenceInteriorCut(InteriorCut, Draw.InteriorCutWindow, Draw.InteriorCutHeights, input.worldPosition))
        {
            discard;
            return output;
        }
        dissolvePosition += Draw.RenderOrigin.xyz;
    }
#endif
    if (alphaReject(input.uv, uvDx, uvDy))
    {
        discard;
        return output;
    }
    if (Draw.Params.y > 0.0 || Draw.Params.z > 0.5)
    {
        float mask = dissolveNoise(dissolvePosition * 6.0);
        bool keep = Draw.Params.z > 0.5 ? mask < Draw.Params.y : mask >= Draw.Params.y;
        if (!keep)
        {
            discard;
            return output;
        }
    }
    output.coverage = float2(1.0, 0.0);
    output.depth = input.position.z;
    output.testDepth = input.position.z - (2.5e-7 + depthSlope);
    return output;
}
