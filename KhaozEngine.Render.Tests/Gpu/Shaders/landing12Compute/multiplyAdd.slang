#if !defined(COMPUTE)
import khaoz.fullscreen;
#endif

[[vk::binding(0, 0)]] ByteAddressBuffer InputBuf;
#if defined(COMPUTE)
[[vk::binding(1, 0)]] RWByteAddressBuffer ResultBuf;
#endif

uint multiplyAddWord()
{
    float a = asfloat(InputBuf.Load(0u));
    float b = asfloat(InputBuf.Load(4u));
    float c = asfloat(InputBuf.Load(8u));

#if defined(UNQUALIFIED)
    float product = a * b;
    float result = product + c;
    return asuint(result);
#else
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float product = a * b;
        precise float result = product + c;
        return asuint(result);
    default:
        // Metal's fma rounds the product separately and preserves the sign of a zero product.
        return asuint(fma(a, b, -0.0f) + c);
    }
#endif
}

#if defined(COMPUTE)
[shader("compute")]
[numthreads(1, 1, 1)]
void computeMain()
{
    ResultBuf.Store(0u, multiplyAddWord());
}
#else
struct Varyings
{
    [[vk::location(0)]] nointerpolation uint Result : TEXCOORD0;
    float4 Position : SV_Position;
};

struct FragmentInput
{
    [[vk::location(0)]] nointerpolation uint Result : TEXCOORD0;
};

[shader("vertex")]
Varyings vertexMain(uint vertexId : SV_VertexID)
{
    const float2 corners[3] = { float2(-1, -1), float2(3, -1), float2(-1, 3) };
    Varyings output;
    output.Result = multiplyAddWord();
    output.Position = float4(corners[proceduralVertexIndex(vertexId)], 0, 1);
    return output;
}

[shader("fragment")]
float4 fragmentMain(FragmentInput input) : SV_Target0
{
    if (input.Result == 0x80000000u)
        return float4(0, 0, 1, 1);
    return input.Result == 0u ? float4(0, 1, 0, 1) : float4(1, 0, 0, 1);
}
#endif
