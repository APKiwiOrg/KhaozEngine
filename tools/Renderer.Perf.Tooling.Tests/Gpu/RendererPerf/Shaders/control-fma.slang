[[vk::binding(0, 0)]] ByteAddressBuffer InputWords;
[[vk::binding(1, 0)]] RWByteAddressBuffer OutputWords;

[ForceInline]
float4 controlFma(float4 value, float scale, float offset)
{
    __target_switch
    {
    case hlsl:
        return mad(value, float4(scale), float4(offset));
    default:
        return fma(value, float4(scale), float4(offset));
    }
}

[shader("compute")]
[numthreads(64, 1, 1)]
void controlCompute(uint3 threadId : SV_DispatchThreadID)
{
    uint i = threadId.x;
    float seed = asfloat(InputWords.Load(i * 4u));
    float4 a = seed + float4(0.0, 0.125, 0.25, 0.375);
    float4 b = seed + float4(0.5, 0.625, 0.75, 0.875);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    a = controlFma(a, 0.999f, 0.001f); b = controlFma(b, 0.998f, 0.002f);
    OutputWords.Store(i * 32u, asuint(a.x)); OutputWords.Store(i * 32u + 4u, asuint(a.y));
    OutputWords.Store(i * 32u + 8u, asuint(a.z)); OutputWords.Store(i * 32u + 12u, asuint(a.w));
    OutputWords.Store(i * 32u + 16u, asuint(b.x)); OutputWords.Store(i * 32u + 20u, asuint(b.y));
    OutputWords.Store(i * 32u + 24u, asuint(b.z)); OutputWords.Store(i * 32u + 28u, asuint(b.w));
}
