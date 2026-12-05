#if defined(SHADOW)
[[vk::binding(0, 0)]] Texture2D<float> SceneDepth;
[[vk::binding(1, 0)]] SamplerComparisonState DepthSampler;
#else
[[vk::binding(0, 0)]] Texture2D<float4> SceneDepth;
[[vk::binding(1, 0)]] SamplerState DepthSampler;
#endif

[shader("vertex")]
float4 vertexMain() : SV_Position { return float4(0, 0, 0, 1); }

#if defined(CALLEE)
[noinline]
#else
[ForceInline]
#endif
float readDepth(float2 uv)
{
#if defined(EXPLICIT)
    return SceneDepth.SampleLevel(DepthSampler, uv, 0.0).x;
#elif defined(SHADOW)
    __target_switch
    {
    case spirv:
        let sampled = __makeCombinedTextureSampler(SceneDepth, DepthSampler);
        let reference = 0.5;
        float4 gathered = spirv_asm { result:$$float4 = OpImageDrefGather $sampled $uv $reference; };
        return gathered.x;
    default:
        return SceneDepth.GatherCmp(DepthSampler, uv, 0.5).x;
    }
#elif defined(GATHER) || defined(OFFSET)
    __target_switch
    {
    case spirv:
        let sampled = __makeCombinedTextureSampler(SceneDepth, DepthSampler);
        let red = 0;
#if defined(OFFSET)
        let offset = int2(1, 0);
        float4 gathered = spirv_asm {
            result:$$float4 = OpImageGather $sampled $uv $red ConstOffset $offset;
        };
#else
        float4 gathered = spirv_asm { result:$$float4 = OpImageGather $sampled $uv $red; };
#endif
        return gathered.x;
    default:
#if defined(OFFSET)
        return SceneDepth.GatherRed(DepthSampler, uv, int2(1, 0)).x;
#else
        return SceneDepth.GatherRed(DepthSampler, uv).x;
#endif
    }
#else
    return SceneDepth.Sample(DepthSampler, uv).x;
#endif
}

[shader("fragment")]
float fragmentMain(float4 position : SV_Position) : SV_Target0
{
    float2 uv = position.xy / 64.0;
    float color = 0.0;
    do {
        if (uv.x < 0.5)
        {
            color = 0.0;
#if !defined(NO_BREAK)
            break;
#endif
        }
        color = readDepth(uv);
    } while (false);
    return color;
}
