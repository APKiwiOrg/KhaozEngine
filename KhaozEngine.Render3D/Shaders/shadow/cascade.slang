import khaoz.interiorcut;
import khaoz.litpacking;
import khaoz.shadowcaster;

#if defined(KHAOZ_SKINNED)
struct CascadeDraw
{
    float4x4 LightMvp;
#if defined(KHAOZ_DISSOLVE)
    float4x4 Model;
    float4 RenderOrigin;
    float4 DissolveParams;
#endif
};

[[vk::binding(0, 0)]] ConstantBuffer<CascadeDraw> VBlock;
[[vk::binding(0, 1)]] ConstantBuffer<LitBonePalette> Palette;
#else
struct CascadeFrame
{
    float4x4 LightViewProj;
#if defined(KHAOZ_DISSOLVE)
    float4 RenderOrigin;
    float4 DissolveParams;
    float4 InteriorCutWindow;
    float4 InteriorCutHeights;
#endif
};

[[vk::binding(0, 0)]] ConstantBuffer<CascadeFrame> U;

#if defined(KHAOZ_CUTOUT)
[[vk::binding(0, 1)]] Texture2D<float4> Albedo;
[[vk::binding(1, 1)]] SamplerState Samp;
[[vk::binding(0, 2)]] Texture2D<float4> InteriorCut;
[[vk::binding(1, 2)]] SamplerState InteriorSamp;
#elif defined(KHAOZ_DISSOLVE)
[[vk::binding(0, 1)]] Texture2D<float4> InteriorCut;
[[vk::binding(1, 1)]] SamplerState InteriorSamp;
#endif
#endif

struct CascadeVaryings
{
    [[vk::location(0)]] float lightDepth : TEXCOORD0;
#if defined(KHAOZ_DISSOLVE)
    [[vk::location(1)]] float3 noisePosition : TEXCOORD1;
    [[vk::location(2)]] float2 dissolve : TEXCOORD2;
    [[vk::location(3)]] float complement : TEXCOORD3;
#if defined(KHAOZ_CUTOUT)
    [[vk::location(4)]] float2 uv : TEXCOORD4;
    [[vk::location(5)]] float cutoff : TEXCOORD5;
    [[vk::location(6)]] float4 cut : TEXCOORD6;
#elif !defined(KHAOZ_SKINNED)
    [[vk::location(4)]] float4 cut : TEXCOORD4;
#endif
#endif
    float4 position : SV_Position;
};

[shader("vertex")]
#if defined(KHAOZ_SKINNED)
CascadeVaryings vertexMain(SkinnedShadowVertex input)
#else
CascadeVaryings vertexMain(RigidShadowVertex input)
#endif
{
    CascadeVaryings output;
#if defined(KHAOZ_SKINNED)
    float4 local = skinnedShadowLocal(input, Palette);
    local.x += skinnedShadowSink(input);
    output.position = projectCascadeCaster(mul(VBlock.LightMvp, local), output.lightDepth);
#if defined(KHAOZ_DISSOLVE)
    float4 world = mul(VBlock.Model, local);
    output.noisePosition = (world.xyz + VBlock.RenderOrigin.xyz) * VBlock.DissolveParams.x;
    output.dissolve = float2(VBlock.DissolveParams.y, 0.0);
    output.complement = VBlock.DissolveParams.z;
#endif
#else
    float4 world = rigidShadowWorld(input);
    output.position = projectCascadeCaster(mul(U.LightViewProj, world), output.lightDepth);
#if defined(KHAOZ_DISSOLVE)
    output.noisePosition = (world.xyz + U.RenderOrigin.xyz) * U.DissolveParams.x;
    output.dissolve = input.dissolve;
    output.complement = input.complement;
    output.cut = float4(world.xyz, input.specParams.w);
#if defined(KHAOZ_CUTOUT)
    output.uv = input.uv;
    output.cutoff = input.specParams.z;
#endif
#endif
#endif
    return output;
}

[shader("fragment")]
float4 fragmentMain(CascadeVaryings input) : SV_Target0
{
#if defined(KHAOZ_DISSOLVE)
#if defined(KHAOZ_CUTOUT)
    // Implicit LOD needs derivatives from before any discard.
    float alpha = Albedo.Sample(Samp, input.uv).a;
#elif !defined(KHAOZ_SKINNED)
    if (input.cut.w > 0.5 && interiorCut(InteriorCut, U.InteriorCutWindow, U.InteriorCutHeights, input.cut.xyz))
    {
        discard;
        return float4(0.0);
    }
#endif

#if defined(KHAOZ_INVERTED)
    if (!survivesShadowDissolve(input.noisePosition, input.dissolve.x, input.complement, true))
    {
        discard;
        return float4(0.0);
    }
#else
    if (!survivesShadowDissolve(input.noisePosition, input.dissolve.x, input.complement, false))
    {
        discard;
        return float4(0.0);
    }
#endif

#if defined(KHAOZ_CUTOUT)
    if (input.cut.w > 0.5 && interiorCut(InteriorCut, U.InteriorCutWindow, U.InteriorCutHeights, input.cut.xyz))
    {
        discard;
        return float4(0.0);
    }
#if defined(KHAOZ_INVERTED)
    // Keep TEXCOORD3 live ahead of the cutout inputs for FXC.
    if (input.cutoff > 0.0 && alpha < input.cutoff + input.complement * 1e-30)
    {
        discard;
        return float4(0.0);
    }
#else
    if (input.cutoff > 0.0 && alpha < input.cutoff)
    {
        discard;
        return float4(0.0);
    }
#endif
#endif
#endif
#if defined(KHAOZ_INVERTED) && !defined(KHAOZ_CUTOUT)
    return writeCascadeDepth(input.lightDepth, 1.0 + input.complement * 1e-30);
#else
    return writeCascadeDepth(input.lightDepth);
#endif
}
