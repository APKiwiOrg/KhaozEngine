[[vk::binding(0, 0)]] ByteAddressBuffer InputBuf;
[[vk::binding(1, 0)]] RWByteAddressBuffer ResultBuf;

float multiplyThenAdd(float a, float b, float c)
{
    __target_switch
    {
    case spirv:
    case hlsl:
        precise float product = a * b;
        precise float result = product + c;
        return result;
    default:
        // Slang inlines a plain multiply into the add in MSL. The fma rounds the product and preserves negative zero.
        return fma(a, b, -0.0f) + c;
    }
}

[shader("compute")]
[numthreads(8, 1, 1)]
void computeMain(uint3 threadId : SV_DispatchThreadID)
{
    uint row = threadId.x;
    uint address = row * 16u;
    uint op = InputBuf.Load(address);
    float a = asfloat(InputBuf.Load(address + 4u));
    float b = asfloat(InputBuf.Load(address + 8u));
    float c = asfloat(InputBuf.Load(address + 12u));

    float result;
    if (op == 0u) result = a + b;
    else if (op == 1u) result = a - b;
    else if (op == 2u) result = a * b;
    else result = multiplyThenAdd(a, b, c);
    ResultBuf.Store(row * 4u, asuint(result));
}
