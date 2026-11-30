module "khaoz.shadowcaster";

import khaoz.dissolve;
import khaoz.litpacking;

public struct RigidShadowVertex
{
    [[vk::location(0)]] public float3 position : TEXCOORD0;
    [[vk::location(1)]] public float3 normal : TEXCOORD1;
    [[vk::location(2)]] public float4 colour : TEXCOORD2;
    [[vk::location(3)]] public float2 uv : TEXCOORD3;
    [[vk::location(4)]] public float4 tangent : TEXCOORD4;
    [[vk::location(5)]] public float4 model0 : TEXCOORD5;
    [[vk::location(6)]] public float4 model1 : TEXCOORD6;
    [[vk::location(7)]] public float4 model2 : TEXCOORD7;
    [[vk::location(8)]] public float4 model3 : TEXCOORD8;
    [[vk::location(9)]] public float4 tint : TEXCOORD9;
    [[vk::location(10)]] public float4 emissive : TEXCOORD10;
    [[vk::location(11)]] public float4 specParams : TEXCOORD11;
#if defined(KHAOZ_DISSOLVE)
    [[vk::location(12)]] public float dynamicMask : TEXCOORD12;
    [[vk::location(13)]] public float2 dissolve : TEXCOORD13;
    [[vk::location(14)]] public float complement : TEXCOORD14;
#endif
};

public struct SkinnedShadowVertex
{
    [[vk::location(0)]] public float3 position : TEXCOORD0;
    [[vk::location(1)]] public float3 normal : TEXCOORD1;
    [[vk::location(2)]] public float4 colour : TEXCOORD2;
    [[vk::location(3)]] public float2 uv : TEXCOORD3;
    [[vk::location(4)]] public float4 boneIndices : TEXCOORD4;
    [[vk::location(5)]] public float4 boneWeights : TEXCOORD5;
    [[vk::location(6)]] public float4 tangent : TEXCOORD6;
};

public float4 rigidShadowWorld(RigidShadowVertex input)
{
    float4x4 model = transpose(float4x4(input.model0, input.model1, input.model2, input.model3));
    float4 world = mul(model, float4(input.position, 1.0));
    // Keep the full vertex signature live for WARP.
    float sink = input.normal.x + input.colour.x;
#if !defined(KHAOZ_CUTOUT)
    sink += input.uv.x;
#endif
    sink += input.tangent.x + input.tint.x + input.emissive.x + input.specParams.x;
#if defined(KHAOZ_DISSOLVE)
    sink += input.dynamicMask;
#endif
    world.x += sink * 1e-30;
    return world;
}

public float4 skinnedShadowLocal(SkinnedShadowVertex input, ConstantBuffer<LitBonePalette> palette)
{
    return mul(blendSkinMatrix(palette, input.boneIndices, input.boneWeights), float4(input.position, 1.0));
}

// WARP needs a contiguous input signature even when the caster only reads positions and bone weights.
public float skinnedShadowSink(SkinnedShadowVertex input)
{
    return (input.normal.x + input.colour.x + input.uv.x + input.tangent.x) * 1e-30;
}

public float4 projectCascadeCaster(float4 clip, out float depth)
{
    // Interpolate the unclamped depth so triangles crossing the near plane keep their true slope.
    depth = clip.z / clip.w;
    clip.z = max(clip.z, 0.0);
    return clip;
}

public float4 writeCascadeDepth(float lightDepth, float alpha = 1.0)
{
    return float4(max(lightDepth, 0.0), 0.0, 0.0, alpha);
}

public bool survivesShadowDissolve(float3 noisePosition, float threshold, float complement, bool inverted)
{
    if (inverted)
    {
        if (threshold > 0.0 && dissolveMaskScaled(noisePosition) >= 1.0 - saturate(threshold))
            return false;
    }
    else if (threshold > 0.0 || complement > 0.5)
    {
        return survivesDissolve(dissolveMaskScaled(noisePosition), saturate(threshold), complement);
    }
    return true;
}
