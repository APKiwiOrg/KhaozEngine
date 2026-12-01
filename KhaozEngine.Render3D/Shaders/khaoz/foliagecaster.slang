module "khaoz.foliagecaster";

import khaoz.foliage;
import khaoz.shadowcaster;

public struct FoliageCascadeFrame
{
    public float4x4 LightViewProj;
    public float4x4 CameraViewProj;
    public float4 RenderOrigin;
};

public struct FoliageCascadeVaryings
{
    [[vk::location(0)]] public float lightDepth : TEXCOORD0;
#if defined(KHAOZ_CUTOUT)
    [[vk::location(1)]] public float2 uv : TEXCOORD1;
    [[vk::location(2)]] public float cutoff : TEXCOORD2;
#endif
    public float4 position : SV_Position;
};

public FoliageCascadeVaryings projectFoliageCaster(FoliageVertex input, FoliageFrame foliage, float3 origin,
    float2 phaseOffset, float4x4 lightViewProjection, float4x4 cameraViewProjection)
{
    FoliagePose pose = deformFoliage(input, foliage, origin, phaseOffset, cameraViewProjection, false);
    // Keep the foliage vertex stream contiguous when FXC optimizes away unused attributes.
    pose.world.x += (input.normal.x + input.colour.x + input.uv.x + input.tangent.x) * 1e-30;
    FoliageCascadeVaryings output;
    float4 clip = projectCascadeCaster(mul(lightViewProjection, pose.world), output.lightDepth);
    output.position = pose.rejected ? float4(2.0, 2.0, 2.0, 1.0) : clip;
#if defined(KHAOZ_CUTOUT)
    output.uv = input.uv;
    output.cutoff = input.parameters.w;
#endif
    return output;
}

#if defined(KHAOZ_CUTOUT)
public float4 writeFoliageCutoutDepth(FoliageCascadeVaryings input, float alpha)
{
    if (input.cutoff > 0.0 && alpha < input.cutoff) discard;
    return writeCascadeDepth(input.lightDepth);
}
#endif
