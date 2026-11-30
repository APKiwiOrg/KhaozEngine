module "outline.mask";

import khaoz.dissolve;

public struct MaskVaryings
{
    [[vk::location(0)]] public float2 uv : TEXCOORD0;
    [[vk::location(1)]] public float3 worldPosition : TEXCOORD1;
    public float4 position : SV_Position;
};

public struct VisibleMaskTargets
{
    public float2 coverage : SV_Target0;
    public float depth : SV_Target1;
    public float testDepth : SV_Depth;
};

public bool survivesAlpha(float alphaCutoff, Texture2D<float4> albedo, SamplerState materialSampler, float2 uv)
{
    return !(alphaCutoff > 0.0 && albedo.Sample(materialSampler, uv).a < alphaCutoff);
}

public bool survivesOutlineDissolve(float threshold, float complement, float3 worldPosition)
{
    if (threshold > 0.0 || complement > 0.5)
        return survivesDissolve(dissolveMask(worldPosition), threshold, complement);
    return true;
}

public VisibleMaskTargets visibleMaskTargets(float depth, float depthSlope)
{
    VisibleMaskTargets output;
    output.coverage = float2(1.0, 0.0);
    output.depth = depth;
    // The composite reconstructs unbiased depth. Only the scene depth test needs the grazing-face bias.
    output.testDepth = depth - (2.5e-7 + depthSlope);
    return output;
}
