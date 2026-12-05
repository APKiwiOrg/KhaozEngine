module "landing12Scene.gatherOracle";

public float4 gatherRedAt(Texture2D<float4> texture, SamplerState sampler, float2 uv)
{
    __target_switch
    {
    case spirv:
        // slangc 2026.23 adds ImageGatherExtended to GatherRed even at zero offset.
        let sampled = __makeCombinedTextureSampler(texture, sampler);
        let red = 0;
        return spirv_asm { result:$$float4 = OpImageGather $sampled $uv $red; };
    default:
        return texture.GatherRed(sampler, uv);
    }
}
